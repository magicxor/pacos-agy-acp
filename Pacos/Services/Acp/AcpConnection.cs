using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pacos.Services.Acp;

/// <summary>
/// The client side of the Agent Client Protocol spoken by <c>agy acp</c>: line-delimited
/// JSON-RPC over an <see cref="IAcpTransport"/>. One connection corresponds to exactly one ACP
/// session (and therefore one agy conversation) and handles one prompt at a time.
/// </summary>
public sealed class AcpConnection : IAsyncDisposable
{
    private const int ProtocolVersion = 1;
    private const string ClientName = "pacos";
    private const string ClientVersion = "0.2.0";

    private const string SessionUpdateMethod = "session/update";
    private const string PermissionRequestMethod = "session/request_permission";
    private const string EndTurnStopReason = "end_turn";
    private const string FailedToolCallStatus = "failed";
    private const int MethodNotFoundCode = -32601;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(120);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ILogger _logger;
    private readonly IAcpTransport _transport;
    private readonly TimeProvider _timeProvider;

    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Lock _turnGate = new();

    // Set from the moment a prompt is sent until its response is read: agy also pushes updates
    // between turns (a background task waking the agent), and that text belongs to no reply.
    private TurnBuffer? _turn;
    private long _nextId;

    public AcpConnection(ILogger logger, IAcpTransport transport, TimeProvider timeProvider)
    {
        _logger = logger;
        _transport = transport;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// True while the underlying agent is running and able to serve requests.
    /// </summary>
    public bool IsAlive => _transport.IsAlive;

    /// <summary>
    /// Starts the agent and the handling of its messages. Must be called exactly once before
    /// any request method.
    /// </summary>
    public void Start() => _transport.Start(OnLineAsync, OnTransportClosed);

    /// <summary>
    /// Performs the ACP <c>initialize</c> handshake. No client capabilities are advertised, so
    /// agy reads and writes files itself, under its own permission rules, and never asks the
    /// client for a terminal.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var parameters = new
        {
            protocolVersion = ProtocolVersion,
            clientCapabilities = new
            {
                fs = new { readTextFile = false, writeTextFile = false },
                terminal = false,
            },
            clientInfo = new { name = ClientName, version = ClientVersion },
        };

        var result = await SendRequestAsync("initialize", parameters, cancellationToken);

        var isSupported = result.ValueKind == JsonValueKind.Object
                          && result.TryGetProperty("protocolVersion", out var version)
                          && version.ValueKind == JsonValueKind.Number
                          && version.TryGetInt32(out var agentVersion)
                          && agentVersion == ProtocolVersion;
        if (!isSupported)
        {
            throw new AcpException($"agy does not speak ACP protocol version {ProtocolVersion}");
        }
    }

    /// <summary>
    /// Signs in with one of the methods agy advertises, e.g. <c>gemini-api-key</c>.
    /// </summary>
    public async Task AuthenticateAsync(string methodId, CancellationToken cancellationToken)
    {
        await SendRequestAsync("authenticate", new { methodId }, cancellationToken);
    }

    /// <summary>
    /// Creates a new ACP session rooted at <paramref name="cwd"/>. No MCP servers are passed:
    /// agy loads them from mcp_config.json (see <see cref="AgyMcpConfigHostedService"/>).
    /// </summary>
    public async Task<AcpSessionInfo> NewSessionAsync(string cwd, CancellationToken cancellationToken)
    {
        var result = await SendRequestAsync(
            "session/new",
            new { cwd, mcpServers = Array.Empty<object>() },
            cancellationToken);

        return AcpSessionInfo.Parse(result);
    }

    /// <summary>
    /// Switches the session's execution mode, e.g. to <c>accept-edits</c>.
    /// </summary>
    public async Task SetModeAsync(string sessionId, string modeId, CancellationToken cancellationToken)
    {
        await SendRequestAsync("session/set_mode", new { sessionId, modeId }, cancellationToken);
    }

    /// <summary>
    /// Sets one of the session's configuration options, e.g. the model it runs on.
    /// </summary>
    public async Task SetConfigOptionAsync(string sessionId, string configId, string value, CancellationToken cancellationToken)
    {
        await SendRequestAsync("session/set_config_option", new { sessionId, configId, value }, cancellationToken);
    }

    /// <summary>
    /// Sends a single user prompt and returns the agent's full text response. A turn still
    /// running at <see cref="AgyTurnTimeouts.Turn"/> is cancelled and reported as timed out,
    /// with whatever text it produced; a turn that is not over within
    /// <see cref="AgyTurnTimeouts.CancelGrace"/> after that raises <see cref="TimeoutException"/>,
    /// whatever agy is stuck on, so the call never outlasts <see cref="AgyTurnTimeouts.Watchdog"/>.
    /// </summary>
    public async Task<AcpPromptResult> PromptAsync(
        string sessionId,
        string promptText,
        AgyTurnTimeouts timeouts,
        CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var completion = RegisterPending(id);

        var turn = new TurnBuffer(id);
        lock (_turnGate)
        {
            _turn = turn;
        }

        try
        {
            var parameters = new
            {
                sessionId,
                prompt = new[] { new { type = "text", text = promptText } },
            };
            var prompt = new JsonRpcMessage { Id = id, Method = "session/prompt", Params = parameters };

            JsonElement result;
            var cancelled = false;
            try
            {
                result = await SendAndAwaitAsync(
                    prompt,
                    completion.Task,
                    timeouts.Turn,
                    $"agy turn exceeded its {timeouts.Turn.TotalSeconds:0}s budget",
                    cancellationToken);
            }
            catch (TimeoutException e)
            {
                cancelled = true;
                _logger.LogWarning(e, "Cancelling the agy turn");
                result = await CancelTurnAsync(sessionId, completion.Task, timeouts.CancelGrace, cancellationToken);
            }

            var (messages, endedOnRefusal, ranSubagent) = CaptureTurn(turn);
            return BuildPromptResult(result, cancelled, messages, endedOnRefusal, ranSubagent);
        }
        finally
        {
            _pending.TryRemove(id, out _);
            DetachTurn(id);
        }
    }

    /// <summary>
    /// Asks agy to cancel the turn and waits for it to end. Any outcome short of the grace
    /// period running out ends the wait, a failure included — agy answering with an error, or
    /// the cancel not getting through at all: the turn is over either way and must not be
    /// mistaken for a transient failure the caller would retry.
    /// </summary>
    private async Task<JsonElement> CancelTurnAsync(
        string sessionId,
        Task<JsonElement> completion,
        TimeSpan grace,
        CancellationToken cancellationToken)
    {
        try
        {
            return await SendAndAwaitAsync(
                new JsonRpcMessage { Method = "session/cancel", Params = new { sessionId } },
                completion,
                grace,
                $"agy did not end the turn within {grace.TotalSeconds:0}s of session/cancel",
                cancellationToken);
        }
        catch (AcpException e)
        {
            _logger.LogWarning(e, "agy failed the turn it was asked to cancel");
            return default;
        }
    }

    /// <summary>
    /// Sends a message and waits for <paramref name="completion"/>, both within
    /// <paramref name="timeout"/>. The send is under the deadline too: it blocks once agy
    /// stops reading its input, and an agy that hangs is what the deadlines are for.
    /// </summary>
    /// <exception cref="TimeoutException">The deadline passed first.</exception>
    private async Task<JsonElement> SendAndAwaitAsync(
        JsonRpcMessage message,
        Task<JsonElement> completion,
        TimeSpan timeout,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(timeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        try
        {
            await SendAsync(message, linked.Token);
            return await completion.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(timeoutMessage, e);
        }
    }

    private AcpPromptResult BuildPromptResult(
        JsonElement result,
        bool cancelled,
        IReadOnlyList<string> messages,
        bool endedOnRefusal,
        bool ranSubagent)
    {
        var stopReason = result.GetStringOrNull("stopReason");
        var endedNormally = stopReason == EndTurnStopReason;

        // A turn that finished just as the deadline passed is complete, not cut short.
        var timedOut = cancelled && !endedNormally;

        // Not a failed turn: a failure is retried, and this one would only be blocked again.
        if (AgySafetyBlock.IsReportedIn(messages))
        {
            return new AcpPromptResult(string.Concat(messages).Trim(), timedOut, ContextPoisoned: true);
        }

        if (!timedOut && AgyErrorNotice.TryExtract(messages) is { } error)
        {
            throw new AgyTurnFailedException($"agy turn failed: {error}");
        }

        if (!cancelled && !endedNormally)
        {
            _logger.LogWarning("agy ended the turn with stop reason '{StopReason}'", stopReason ?? "(none)");
        }

        return new AcpPromptResult(ComposeReply(messages, ranSubagent), timedOut, EndedOnRefusal: endedNormally && endedOnRefusal);
    }

    /// <summary>
    /// The text of the reply: every message of the turn, less what the agent said while
    /// waiting for a subagent (see <see cref="AgySubagentTurn"/>).
    /// </summary>
    private string ComposeReply(IReadOnlyList<string> messages, bool ranSubagent)
    {
        if (!ranSubagent)
        {
            return string.Concat(messages);
        }

        var reply = AgySubagentTurn.ReplyOf(messages);
        var leftOut = messages.Count - reply.Count;

        if (leftOut > 0 && _logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation(
                "Left {Count} message(s) the agent wrote while waiting for a subagent out of the reply: {Text}",
                leftOut,
                string.Concat(messages.Take(leftOut)));
        }

        return string.Concat(reply);
    }

    private (IReadOnlyList<string> Messages, bool EndedOnRefusal, bool RanSubagent) CaptureTurn(TurnBuffer turn)
    {
        lock (_turnGate)
        {
            return (turn.ToMessages(), turn.EndedOnRefusal, turn.RanSubagent);
        }
    }

    private async Task<JsonElement> SendRequestAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var completion = RegisterPending(id);

        try
        {
            return await SendAndAwaitAsync(
                new JsonRpcMessage { Id = id, Method = method, Params = parameters },
                completion.Task,
                HandshakeTimeout,
                $"agy '{method}' request timed out after {HandshakeTimeout.TotalSeconds:0}s",
                cancellationToken);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private TaskCompletionSource<JsonElement> RegisterPending(long id)
    {
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        return completion;
    }

    private async Task SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        if (!_transport.IsAlive)
        {
            throw new AcpException("agy connection is not alive");
        }

        var json = JsonSerializer.Serialize(message, JsonOptions);

        try
        {
            await _transport.SendLineAsync(json, cancellationToken);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new AcpException("Failed to send a message to agy", e);
        }

        _logger.LogTrace("acp_send {Json}", json);
    }

    /// <summary>
    /// Handles one line from agy. It runs on the transport's read loop, so it must never throw:
    /// an exception here would stop the loop and leave every later message unread.
    /// </summary>
    private async Task OnLineAsync(string line, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        _logger.LogTrace("acp_recv {Line}", line);

        try
        {
            using var document = JsonDocument.Parse(line);
            await DispatchAsync(document.RootElement, cancellationToken);
        }
        catch (JsonException e)
        {
            _logger.LogWarning(e, "Failed to parse agy output line: {Line}", line);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to handle agy message: {Line}", line);
        }
    }

    private async Task DispatchAsync(JsonElement root, CancellationToken cancellationToken)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var hasId = root.TryGetProperty("id", out var id) && id.ValueKind != JsonValueKind.Null;

        if (root.GetStringOrNull("method") is { } method)
        {
            // A message with a method is a request when it carries an id, and a notification
            // otherwise. Requests must be answered, or agy waits on them for the rest of the turn.
            if (hasId)
            {
                await AnswerAgentRequestAsync(method, id.Clone(), root, cancellationToken);
            }
            else if (method == SessionUpdateMethod)
            {
                HandleSessionUpdate(root);
            }

            return;
        }

        if (hasId
            && id.ValueKind == JsonValueKind.Number
            && id.TryGetInt64(out var requestId)
            && _pending.TryRemove(requestId, out var completion))
        {
            // Here, on the read loop, and not where the prompt's caller resumes: by then the
            // loop may already have read whatever agy sent after the response.
            DetachTurn(requestId);
            CompletePending(completion, root);
        }
    }

    /// <summary>
    /// Ends the collecting of agent text for the prompt with this request id, if it is still
    /// the one in flight.
    /// </summary>
    private void DetachTurn(long requestId)
    {
        lock (_turnGate)
        {
            if (_turn?.RequestId == requestId)
            {
                _turn = null;
            }
        }
    }

    private async Task AnswerAgentRequestAsync(string method, JsonElement id, JsonElement root, CancellationToken cancellationToken)
    {
        if (method != PermissionRequestMethod)
        {
            _logger.LogWarning("Rejected unsupported agy request '{Method}'", method);
            await SendAsync(
                new JsonRpcMessage
                {
                    Id = id,
                    Error = new { code = MethodNotFoundCode, message = $"method not found: {method}" },
                },
                cancellationToken);
            return;
        }

        var parameters = root.GetMemberOrNull("params", JsonValueKind.Object) ?? default;
        var outcome = AcpPermissionResponder.Reject(parameters);

        _logger.LogWarning(
            "Denied agy permission request: {Request} (outcome: {Outcome})",
            AcpPermissionResponder.Describe(parameters),
            outcome.Outcome);

        // Before the answer goes out: whatever agy sends in reaction to it comes after.
        lock (_turnGate)
        {
            _turn?.NoteRefusal();
        }

        await SendAsync(new JsonRpcMessage { Id = id, Result = new { outcome } }, cancellationToken);
    }

    private static void CompletePending(TaskCompletionSource<JsonElement> completion, JsonElement root)
    {
        if (root.GetMemberOrNull("error", JsonValueKind.Object) is { } error)
        {
            completion.TrySetException(AcpException.FromJsonRpcError(error));
            return;
        }

        completion.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
    }

    private void HandleSessionUpdate(JsonElement root)
    {
        if (root.GetMemberOrNull("params", JsonValueKind.Object)?.GetMemberOrNull("update", JsonValueKind.Object) is not { } update)
        {
            return;
        }

        switch (update.GetStringOrNull("sessionUpdate"))
        {
            case "agent_message_chunk":
                AppendMessageChunk(update);
                break;
            case "agent_thought_chunk":
                NoteAgentActivity();
                break;
            case "tool_call":
                NoteToolCall(update);
                _logger.LogDebug("agy tool call: {Title}", update.GetStringOrNull("title") ?? "(untitled)");
                break;
            case "tool_call_update":
                LogToolCallOutcome(update);
                break;
        }
    }

    /// <summary>
    /// Logs how a tool call ended, where that is worth a line: any call that failed, and
    /// every file move - with what it was asked to move where, and the answer it got
    /// (see <see cref="AgyFileMove"/>).
    /// </summary>
    private void LogToolCallOutcome(JsonElement update)
    {
        if (update.GetStringOrNull("status") == FailedToolCallStatus)
        {
            _logger.LogInformation("agy tool call failed: {Title}", update.GetStringOrNull("title") ?? "(untitled)");
        }

        if (AgyFileMove.FromToolCallUpdate(update) is { } move)
        {
            _logger.LogInformation(
                "agy move_file {Outcome}: {Arguments} -> {Answer}",
                move.Succeeded ? "succeeded" : "failed",
                move.Arguments,
                move.Answer);
        }
    }

    private void AppendMessageChunk(JsonElement update)
    {
        var text = update.GetMemberOrNull("content", JsonValueKind.Object)?.GetStringOrNull("text");
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var messageId = update.GetStringOrNull("messageId");

        lock (_turnGate)
        {
            if (_turn is null)
            {
                _logger.LogDebug("Dropped {Length} characters of agent text received outside a turn", text.Length);
                return;
            }

            _turn.Append(messageId, text);
        }
    }

    private void NoteAgentActivity()
    {
        lock (_turnGate)
        {
            _turn?.NoteAgentActivity();
        }
    }

    private void NoteToolCall(JsonElement toolCall)
    {
        var launchesSubagent = AgySubagentTurn.IsLaunch(toolCall);

        lock (_turnGate)
        {
            _turn?.NoteToolCall(launchesSubagent);
        }
    }

    private void OnTransportClosed() => FailAllPending(new AcpException("agy process exited"));

    private void FailAllPending(Exception exception)
    {
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var completion))
            {
                completion.TrySetException(exception);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _transport.DisposeAsync();
        FailAllPending(new AcpException("agy connection disposed"));
    }

    /// <summary>
    /// The agent text of one turn, kept per message: agy tags every chunk with the id of the
    /// message it belongs to, and whether a turn failed is decided message by message
    /// (see <see cref="AgyErrorNotice"/>).
    /// </summary>
    private sealed class TurnBuffer
    {
        private readonly List<(string? MessageId, StringBuilder Text)> _messages = [];

        public TurnBuffer(long requestId)
        {
            RequestId = requestId;
        }

        /// <summary>
        /// The id of the <c>session/prompt</c> request whose reply this is.
        /// </summary>
        public long RequestId { get; }

        /// <summary>
        /// True while the last thing that happened in the turn is a permission request Pacos
        /// refused: the agent has not been heard from since - no text, no thought, no tool
        /// call. A turn that ends in this state was ended by agy over the refusal.
        /// </summary>
        public bool EndedOnRefusal { get; private set; }

        /// <summary>
        /// True once the agent has launched a subagent in the turn: what it said before its
        /// last message is then no part of the reply (see <see cref="AgySubagentTurn"/>).
        /// </summary>
        public bool RanSubagent { get; private set; }

        public void NoteRefusal() => EndedOnRefusal = true;

        public void NoteAgentActivity() => EndedOnRefusal = false;

        public void NoteToolCall(bool launchesSubagent)
        {
            EndedOnRefusal = false;
            RanSubagent |= launchesSubagent;
        }

        public void Append(string? messageId, string text)
        {
            EndedOnRefusal = false;

            if (_messages.Count > 0 && _messages[^1].MessageId == messageId)
            {
                _messages[^1].Text.Append(text);
                return;
            }

            _messages.Add((messageId, new StringBuilder(text)));
        }

        public IReadOnlyList<string> ToMessages() => [.. _messages.Select(static message => message.Text.ToString())];
    }

    private sealed class JsonRpcMessage
    {
        [JsonPropertyName("jsonrpc")]
        public string JsonRpc => "2.0";

        // A number for requests Pacos sends; the id of an agy request is echoed back verbatim.
        [JsonPropertyName("id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public object? Id { get; init; }

        [JsonPropertyName("method")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Method { get; init; }

        [JsonPropertyName("params")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public object? Params { get; init; }

        [JsonPropertyName("result")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public object? Result { get; init; }

        [JsonPropertyName("error")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public object? Error { get; init; }
    }
}
