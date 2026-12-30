using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Options;
using Pacos.Constants;
using Pacos.Models.Options;

namespace Pacos.Services.Acp;

/// <summary>
/// Owns one long-lived <c>agy acp</c> process — one <see cref="AcpConnection"/>, one ACP
/// session, one agy conversation — per Telegram chat. A process per chat, rather than one
/// process serving every chat's session, is what gives each chat its own environment
/// (see <see cref="TelegramChatIdEnvironmentVariable"/>) and keeps one chat's hung or crashed
/// agent from taking the others down.
/// </summary>
public sealed class AcpSessionPool : IAsyncDisposable
{
    /// <summary>
    /// Carries the Telegram chat id into the chat's agy process and, by inheritance,
    /// into every MCP server agy spawns for it (verified: agy passes its own environment
    /// on to stdio MCP servers, merged with the per-server <c>env</c> block of
    /// mcp_config.json, which takes precedence). That is the only channel by which a
    /// stateful MCP server can learn which chat it is serving without the model being
    /// able to influence it — a chat id passed as a tool argument could be silently
    /// wrong, and no server-side validation can tell a wrong chat id from a right one.
    /// Deliberately outside the <c>Pacos__</c> configuration namespace that
    /// <see cref="BuildEnvironment"/> strips: it is agent-facing state, not bot config.
    /// </summary>
    public const string TelegramChatIdEnvironmentVariable = "TELEGRAM_CHAT_ID";

    private const string AcpSubcommand = "acp";

    // The only way left to switch telemetry off from here: agy no longer reads
    // enableTelemetry from settings.json, where the policy used to set it.
    private const string DisableTelemetryFlag = "--disable-telemetry";

    // The agent may answer the first continuation with another action that is refused; past
    // the second the reply is delivered as it is rather than asked for again.
    private const int MaxContinuationsAfterRefusal = 2;

    private static readonly TimeSpan IdleSweepInterval = TimeSpan.FromMinutes(1);

    private readonly ILogger<AcpSessionPool> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly string _command;
    private readonly IReadOnlyList<string> _args;
    private readonly string _root;
    private readonly AgyTurnTimeouts _turnTimeouts;
    private readonly TimeSpan _idleTimeout;
    private readonly PacosOptions _options;
    private readonly string? _fallbackModel;
    private readonly Func<string, IReadOnlyDictionary<string, string?>, IAcpTransport> _transportFactory;
    private readonly ITimer? _idleSweepTimer;

    private readonly ConcurrentDictionary<long, ChatSession> _sessions = new();
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<long, DateTimeOffset> _lastPromptAt = new();

    private Task _idleSweep = Task.CompletedTask;
    private int _idleSweepRunning;

    public AcpSessionPool(ILogger<AcpSessionPool> logger, IOptions<PacosOptions> options, TimeProvider timeProvider)
        : this(logger, options, timeProvider, transportFactory: null)
    {
    }

    /// <summary>
    /// <paramref name="transportFactory"/> (working directory, environment) lets tests put a
    /// scripted transport in place of the agy process.
    /// </summary>
    internal AcpSessionPool(
        ILogger<AcpSessionPool> logger,
        IOptions<PacosOptions> options,
        TimeProvider timeProvider,
        Func<string, IReadOnlyDictionary<string, string?>, IAcpTransport>? transportFactory)
    {
        _logger = logger;
        _timeProvider = timeProvider;
        _transportFactory = transportFactory ?? CreateProcessTransport;

        var value = options.Value;
        _command = value.AgyAcpCommand;
        _args = BuildArguments(value);
        _turnTimeouts = AgyTurnTimeouts.FromBudget(value.PromptTimeoutSeconds);
        _idleTimeout = TimeSpan.FromMinutes(value.SessionIdleTimeoutMinutes);
        _root = ResolveRoot(value);
        _options = value;
        _fallbackModel = ResolveFallbackModel(value);

        if (_idleTimeout > TimeSpan.Zero)
        {
            _idleSweepTimer = timeProvider.CreateTimer(OnIdleSweepTick, state: null, IdleSweepInterval, IdleSweepInterval);
        }
    }

    /// <summary>
    /// The command line of a chat's agy process: the <c>acp</c> subcommand, the flags Pacos
    /// always passes, then <see cref="PacosOptions.AgyAcpArgs"/>.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(PacosOptions options)
        => [AcpSubcommand, DisableTelemetryFlag, .. options.AgyAcpArgs];

    /// <summary>
    /// A fallback equal to the primary model would only repeat the same doomed
    /// call against the same quota pool, so it is treated as "not configured".
    /// </summary>
    private static string? ResolveFallbackModel(PacosOptions options)
    {
        var fallback = options.FallbackChatModel;
        if (string.IsNullOrWhiteSpace(fallback)
            || string.Equals(fallback, options.ChatModel, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return fallback;
    }

    /// <summary>
    /// Resolves the root directory under which per-chat working directories live.
    /// Shared with the security policy and the MCP config so the filesystem allow-list
    /// matches. Any trailing path separator is trimmed here (the single source of truth):
    /// a configured value like "/data/work/" would otherwise be inlined into the FileMove
    /// target regex as "...//[^/]+/..." and never match the real, Path.Combine-normalized
    /// output path, silently denying every file delivery. Path.TrimEndingDirectorySeparator
    /// preserves filesystem roots ("/" and "C:\" stay intact rather than collapsing to an
    /// empty or non-absolute path).
    /// </summary>
    public static string ResolveRoot(PacosOptions options)
    {
        var root = string.IsNullOrWhiteSpace(options.WorkingDirectoryRoot)
            ? Path.Combine(Path.GetTempPath(), "pacos-agy")
            : options.WorkingDirectoryRoot;

        return Path.TrimEndingDirectorySeparator(root);
    }

    /// <summary>
    /// Returns the per-chat working directory (created lazily on first prompt).
    /// This is the directory agy treats as the workspace and where steering files
    /// and the input, temp and output folders live.
    /// </summary>
    public string GetWorkingDirectory(long chatId)
    {
        return Path.Combine(_root, chatId.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Sends a prompt for the given chat, creating or reusing its dedicated
    /// agy session. On a turn timeout or protocol error the session is torn down so
    /// the next prompt starts a fresh process. A quota failure (HTTP 429 /
    /// RESOURCE_EXHAUSTED) on the primary model is retried once on the configured
    /// fallback model, which is billed against a separate quota pool.
    /// </summary>
    /// <param name="chatId">The chat whose session takes the prompt.</param>
    /// <param name="promptText">The prompt.</param>
    /// <param name="hasProducedOutput">
    /// Tells whether the turn has left anything deliverable behind, such as output files; only
    /// the caller knows where the agent puts them. Asked when agy fails a turn: output is then
    /// delivered as it is, without text, instead of being discarded with the failed turn.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait for the reply.</param>
    public async Task<AcpPromptResult> PromptAsync(
        long chatId,
        string promptText,
        Func<bool> hasProducedOutput,
        CancellationToken cancellationToken)
    {
        var gate = GetGate(chatId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            await ResetSessionIfIdleAsync(chatId);

            var session = await EnsureSessionAsync(chatId, modelOverride: null, cancellationToken);
            try
            {
                var result = await RunPromptAsync(session, promptText, hasProducedOutput, cancellationToken);
                await RemoveSessionIfPoisonedAsync(chatId, result);
                return result;
            }
            catch (AcpException e) when (_fallbackModel is not null && session.ModelOverride is null && e.IsQuotaError)
            {
                _logger.LogWarning(e, "agy prompt failed for chat {ChatId}; tearing down session", chatId);
                await RemoveSessionAsync(chatId);
                return await PromptWithFallbackModelAsync(chatId, promptText, hasProducedOutput, cancellationToken);
            }
            catch (Exception e) when (e is AcpException or AgyTurnTimeoutException)
            {
                _logger.LogWarning(e, "agy prompt failed for chat {ChatId}; tearing down session", chatId);
                await RemoveSessionAsync(chatId);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Retries a quota-failed prompt once on the fallback model. On success the
    /// fallback session stays active for the chat (preserving the conversation
    /// context of follow-up turns) until it is next torn down, after which the
    /// chat returns to the primary model.
    /// </summary>
    private async Task<AcpPromptResult> PromptWithFallbackModelAsync(
        long chatId,
        string promptText,
        Func<bool> hasProducedOutput,
        CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "Quota exhausted for chat {ChatId}; retrying once with fallback model {FallbackModel}",
            chatId,
            _fallbackModel);

        var session = await EnsureSessionAsync(chatId, _fallbackModel, cancellationToken);
        try
        {
            var result = await RunPromptAsync(session, promptText, hasProducedOutput, cancellationToken);
            await RemoveSessionIfPoisonedAsync(chatId, result);
            return result;
        }
        catch (Exception e) when (e is AcpException or AgyTurnTimeoutException)
        {
            _logger.LogWarning(e, "Fallback-model prompt failed for chat {ChatId}; tearing down session", chatId);
            await RemoveSessionAsync(chatId);
            throw;
        }
    }

    /// <summary>
    /// Does what the reset command would once the safety filters have blocked a turn: every
    /// later prompt of the session would be blocked over the same conversation. Must be called
    /// while holding the chat's gate.
    /// </summary>
    private async Task RemoveSessionIfPoisonedAsync(long chatId, AcpPromptResult result)
    {
        if (!result.ContextPoisoned)
        {
            return;
        }

        _logger.LogWarning("Content safety filters blocked a turn of chat {ChatId}; resetting its session: {Text}", chatId, result.Text);
        await RemoveSessionAsync(chatId);
    }

    /// <summary>
    /// Runs one turn. The connection cancels an over-budget turn itself and reports it through
    /// <see cref="AcpPromptResult.TimedOut"/>, so a <see cref="TimeoutException"/> from it means
    /// agy did not even end the cancelled turn. That still consumed the whole budget, so it is
    /// surfaced as a non-retryable <see cref="AgyTurnTimeoutException"/> rather than as the plain
    /// <see cref="TimeoutException"/> that session setup uses for its retryable handshake
    /// timeouts.
    /// <para>
    /// A turn agy failed after it had produced output is not a failure to the caller: the output
    /// is worth more than another attempt, which would start over next to it — on the fallback
    /// model or in a retry. The session stays, like after any other turn that ended early.
    /// </para>
    /// </summary>
    private async Task<AcpPromptResult> RunPromptAsync(
        ChatSession session,
        string promptText,
        Func<bool> hasProducedOutput,
        CancellationToken cancellationToken)
    {
        try
        {
            return await PromptToTheEndAsync(session, promptText, cancellationToken);
        }
        catch (AgyTurnFailedException e) when (hasProducedOutput())
        {
            _logger.LogWarning(e, "agy failed a turn that had already produced output; delivering the output");
            return new AcpPromptResult(string.Empty, TimedOut: false);
        }
        catch (TimeoutException e)
        {
            throw new AgyTurnTimeoutException(e.Message, e);
        }
    }

    /// <summary>
    /// Sends the prompt and, as long as agy ends the turn on a permission request Pacos
    /// refused, takes the turn up again. agy takes such a refusal for the user stopping the
    /// agent: it ends the turn there and then, before the agent has said a word about it, and
    /// the reply would be cut short or empty. The follow-up prompt tells the agent what
    /// happened and lets it finish the reply. All of it comes out of the one budget of the turn.
    /// </summary>
    private async Task<AcpPromptResult> PromptToTheEndAsync(
        ChatSession session,
        string promptText,
        CancellationToken cancellationToken)
    {
        var startedAt = _timeProvider.GetTimestamp();
        var result = await session.Connection.PromptAsync(session.SessionId, promptText, _turnTimeouts, cancellationToken);

        for (var continuation = 1; result.EndedOnRefusal && continuation <= MaxContinuationsAfterRefusal; continuation++)
        {
            if (_turnTimeouts.After(_timeProvider.GetElapsedTime(startedAt)) is not { } remaining)
            {
                break;
            }

            _logger.LogInformation(
                "agy ended the turn on a refused permission request; continuing it ({Continuation} of at most {MaxContinuations})",
                continuation,
                MaxContinuationsAfterRefusal);

            try
            {
                var next = await session.Connection.PromptAsync(
                    session.SessionId,
                    Const.RefusedActionContinuationPrompt,
                    remaining,
                    cancellationToken);
                result = result.FollowedBy(next);
            }
            catch (AgyTurnFailedException e) when (!string.IsNullOrWhiteSpace(result.Text))
            {
                // The rule of AgyErrorNotice, across prompts: an error that follows real
                // content does not undo the reply so far, which is worth more than starting over.
                _logger.LogWarning(e, "agy failed the continuation of a turn; delivering the reply so far");
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// Tears down the chat's session when it has been idle past the configured
    /// timeout, so the next prompt starts a fresh conversation (exactly as the
    /// reset command would) instead of resuming — and paying the tokens for — a
    /// long-stale context. Also stamps the chat's last-prompt time. Must be
    /// called while holding the chat's gate. The idle sweep normally gets there first;
    /// this covers the time between two of its runs.
    /// </summary>
    private async Task ResetSessionIfIdleAsync(long chatId)
    {
        var now = _timeProvider.GetUtcNow();
        DateTimeOffset? lastPromptAt = _lastPromptAt.TryGetValue(chatId, out var last) ? last : null;
        _lastPromptAt[chatId] = now;

        if (!IsIdleTimeoutExpired(lastPromptAt, now, _idleTimeout) || !_sessions.ContainsKey(chatId))
        {
            return;
        }

        _logger.LogInformation(
            "Chat {ChatId} has been idle since {LastPromptAt:u} (timeout {IdleTimeout}); starting a fresh session",
            chatId,
            lastPromptAt,
            _idleTimeout);
        await RemoveSessionAsync(chatId);
    }

    /// <summary>
    /// True when the previous activity is older than the idle timeout. A
    /// non-positive timeout disables the check, and a chat with no recorded
    /// activity (first prompt since startup) is never considered idle.
    /// </summary>
    public static bool IsIdleTimeoutExpired(DateTimeOffset? lastActivityAt, DateTimeOffset now, TimeSpan idleTimeout)
    {
        return idleTimeout > TimeSpan.Zero
               && lastActivityAt is not null
               && now - lastActivityAt.Value > idleTimeout;
    }

    private void OnIdleSweepTick(object? state)
    {
        if (Interlocked.CompareExchange(ref _idleSweepRunning, 1, 0) != 0)
        {
            return;
        }

        _idleSweep = SweepIdleSessionsAsync();
    }

    /// <summary>
    /// Disposes the sessions of chats that have gone idle. An idle session is no longer just
    /// bookkeeping: it is a running agy process with every stdio MCP server it started, held
    /// until the chat's next prompt — which for a chat that has fallen silent may never come.
    /// </summary>
    private async Task SweepIdleSessionsAsync()
    {
        try
        {
            foreach (var chatId in _sessions.Keys)
            {
                await RemoveSessionIfIdleAsync(chatId);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Idle session sweep failed");
        }
        finally
        {
            Volatile.Write(ref _idleSweepRunning, 0);
        }
    }

    private async Task RemoveSessionIfIdleAsync(long chatId)
    {
        if (!IsIdle(chatId))
        {
            return;
        }

        // A chat in the middle of a prompt holds its gate and is not idle, whatever its
        // timestamp says, so the sweep never waits for one.
        var gate = GetGate(chatId);
        if (!await gate.WaitAsync(TimeSpan.Zero))
        {
            return;
        }

        try
        {
            if (IsIdle(chatId))
            {
                _logger.LogInformation("Chat {ChatId} has gone idle (timeout {IdleTimeout}); disposing its session", chatId, _idleTimeout);
                await RemoveSessionAsync(chatId);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private bool IsIdle(long chatId)
    {
        DateTimeOffset? lastPromptAt = _lastPromptAt.TryGetValue(chatId, out var last) ? last : null;
        return IsIdleTimeoutExpired(lastPromptAt, _timeProvider.GetUtcNow(), _idleTimeout);
    }

    /// <summary>
    /// Tears down the agy session for a chat so the next prompt begins a new
    /// conversation with no memory of prior turns.
    /// </summary>
    public async Task ResetAsync(long chatId)
    {
        var gate = GetGate(chatId);
        await gate.WaitAsync();
        try
        {
            await RemoveSessionAsync(chatId);
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim GetGate(long chatId) => _locks.GetOrAdd(chatId, _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Returns the chat's live session or creates a new one. The model override
    /// applies only when a new session is created (an existing alive session is
    /// returned as-is), so callers that need a specific model must tear the old
    /// session down first.
    /// </summary>
    private async Task<ChatSession> EnsureSessionAsync(long chatId, string? modelOverride, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(chatId, out var existing))
        {
            if (existing.Connection.IsAlive)
            {
                return existing;
            }

            await RemoveSessionAsync(chatId);
        }

        var workingDir = GetWorkingDirectory(chatId);
        Directory.CreateDirectory(workingDir);

        var environment = BuildEnvironment(
            _options,
            chatId,
            Environment.GetEnvironmentVariables().Keys.OfType<string>());
        var model = modelOverride ?? _options.ChatModel;

        // The connection owns the transport and disposes it with itself.
        var connection = new AcpConnection(_logger, _transportFactory(workingDir, environment), _timeProvider);
        try
        {
            connection.Start();
            await connection.InitializeAsync(cancellationToken);
            var sessionInfo = await AcpSessionSetup.OpenAsync(
                connection,
                workingDir,
                model,
                canAuthenticateWithGeminiApiKey: !string.IsNullOrWhiteSpace(_options.GeminiApiKey),
                cancellationToken);

            var session = new ChatSession(connection, sessionInfo.SessionId, modelOverride);
            _sessions[chatId] = session;
            _logger.LogInformation(
                "Created agy session {SessionId} for chat {ChatId} (model: {Model})",
                sessionInfo.SessionId,
                chatId,
                model);
            return session;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private AcpProcessTransport CreateProcessTransport(string workingDir, IReadOnlyDictionary<string, string?> environment)
        => new(_logger, _command, _args, workingDir, environment, _timeProvider);

    private async Task RemoveSessionAsync(long chatId)
    {
        if (_sessions.TryRemove(chatId, out var session))
        {
            await session.Connection.DisposeAsync();
            _logger.LogInformation("Disposed agy session for chat {ChatId}", chatId);
        }
    }

    /// <summary>
    /// Builds the environment for one chat's agy process. CliWrap layers the result on
    /// top of the inherited environment (null removes a variable): the bot's own
    /// configuration is stripped so secrets such as the Telegram token can never reach the
    /// spawned agent, then only what agy legitimately needs is injected. The injections come
    /// last on purpose, so they win over any inherited value of the same name.
    /// <para>
    /// Public — and taking the inherited variable names as an argument instead of reading the
    /// process environment itself — so tests can pin both the stripping and the per-chat
    /// <see cref="TelegramChatIdEnvironmentVariable"/> without touching global state.
    /// </para>
    /// </summary>
    public static Dictionary<string, string?> BuildEnvironment(
        PacosOptions options,
        long chatId,
        IEnumerable<string> inheritedVariableNames)
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in inheritedVariableNames)
        {
            if (name.StartsWith("Pacos__", StringComparison.OrdinalIgnoreCase))
            {
                environment[name] = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(options.GeminiApiKey))
        {
            environment["GEMINI_API_KEY"] = options.GeminiApiKey;
        }

        environment[TelegramChatIdEnvironmentVariable] = chatId.ToString(CultureInfo.InvariantCulture);

        return environment;
    }

    public async ValueTask DisposeAsync()
    {
        if (_idleSweepTimer is not null)
        {
            await _idleSweepTimer.DisposeAsync();
        }

        // The timer only starts sweeps; one may still be running, and it uses the gates
        // disposed below.
        await _idleSweep;
        _idleSweep.Dispose();

        foreach (var chatId in _sessions.Keys.ToArray())
        {
            await RemoveSessionAsync(chatId);
        }

        foreach (var semaphore in _locks.Values)
        {
            semaphore.Dispose();
        }

        _locks.Clear();
    }

    private sealed record ChatSession(AcpConnection Connection, string SessionId, string? ModelOverride);
}
