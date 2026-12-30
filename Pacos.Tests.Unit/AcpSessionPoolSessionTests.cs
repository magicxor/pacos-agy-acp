using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Pacos.Constants;
using Pacos.Models.Options;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AcpSessionPoolSessionTests
{
    private const long ChatId = -100111;
    private const long OtherChatId = -100222;
    private const string ChatModel = "Gemini 4 Hydrogen (High)";
    private const string FallbackModel = "Claude Sonnet 5.5 (Medium)";
    private const string SetConfigOption = "session/set_config_option";
    private const string Prompt = "session/prompt";

    private static readonly Func<bool> NoOutput = static () => false;
    private static readonly Func<bool> SomeOutput = static () => true;

    private static readonly string[] SessionSetupThenTwoPrompts =
    [
        "initialize", "session/new", "session/set_mode", SetConfigOption, Prompt, Prompt,
    ];

    [Test]
    public async Task PromptAsync_OpensOneSessionPerChat_AndReusesItForLaterPrompts()
    {
        var agy = new ScriptedAgy(static (_, request) => Reply(request, "ответ"));
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        var first = await pool.PromptAsync(ChatId, "раз", NoOutput, CancellationToken.None);
        var second = await pool.PromptAsync(ChatId, "два", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.Text, Is.EqualTo("ответ"));
            Assert.That(second.Text, Is.EqualTo("ответ"));
            Assert.That(agy.Processes, Has.Count.EqualTo(1));
            Assert.That(agy.Processes[0].SentMethods, Is.EqualTo(SessionSetupThenTwoPrompts));
            Assert.That(ModelsSelectedBy(agy.Processes[0]), Is.EqualTo(new[] { ChatModel }));
        });
    }

    [Test]
    public async Task PromptAsync_StartsEveryChatsAgyWithItsOwnChatId()
    {
        var agy = new ScriptedAgy(static (_, request) => Reply(request, "ok"));
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
        await pool.PromptAsync(OtherChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(agy.Processes, Has.Count.EqualTo(2));
            Assert.That(agy.Environments[0][AcpSessionPool.TelegramChatIdEnvironmentVariable], Is.EqualTo("-100111"));
            Assert.That(agy.Environments[1][AcpSessionPool.TelegramChatIdEnvironmentVariable], Is.EqualTo("-100222"));
        });
    }

    /// <summary>
    /// The whole chain behind the fallback model: agy reports the exhausted quota as an
    /// ordinary reply (the captured one), which has to end up as a retry on the other model.
    /// </summary>
    [Test]
    public async Task PromptAsync_RetriesOnTheFallbackModel_WhenThePrimaryModelIsOutOfQuota()
    {
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        var agy = new ScriptedAgy((process, request) => process == 0
            ? [quotaNotice, AcpWire.Result(request, EndTurn)]
            : Reply(request, "ответ запасной модели"));
        await using var pool = CreatePool(agy, new FakeTimeProvider(), fallbackModel: FallbackModel);

        var result = await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
        var followUp = await pool.PromptAsync(ChatId, "ещё", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo("ответ запасной модели"));
            Assert.That(followUp.Text, Is.EqualTo("ответ запасной модели"));
            Assert.That(agy.Processes, Has.Count.EqualTo(2));
            Assert.That(agy.Processes[0].IsAlive, Is.False);
            Assert.That(ModelsSelectedBy(agy.Processes[0]), Is.EqualTo(new[] { ChatModel }));
            Assert.That(ModelsSelectedBy(agy.Processes[1]), Is.EqualTo(new[] { FallbackModel }));
        });
    }

    /// <summary>
    /// A turn that wrote its files and then ran out of quota has done its work: the files go
    /// out as they are. Falling back would redo the turn next to them, and failing would
    /// throw them away with the turn's workspace.
    /// </summary>
    [Test]
    public async Task PromptAsync_ReturnsAnEmptyReply_WhenTheFailedTurnHadProducedOutput()
    {
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        var agy = new ScriptedAgy((_, request) => [quotaNotice, AcpWire.Result(request, EndTurn)]);
        await using var pool = CreatePool(agy, new FakeTimeProvider(), fallbackModel: FallbackModel);

        var result = await pool.PromptAsync(ChatId, "нарисуй график", SomeOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.Empty);
            Assert.That(result.TimedOut, Is.False);
            Assert.That(agy.Processes, Has.Count.EqualTo(1));
            Assert.That(agy.Processes[0].IsAlive, Is.True);
            Assert.That(ModelsSelectedBy(agy.Processes[0]), Is.EqualTo(new[] { ChatModel }));
        });
    }

    /// <summary>
    /// agy ends a turn on a permission request Pacos refused before the agent can say anything
    /// about it. The pool tells the agent what happened, and the reply is both parts.
    /// </summary>
    [Test]
    public async Task PromptAsync_ContinuesATurnAgyEndedOnARefusedPermissionRequest()
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var agy = new ScriptedAgy((_, request) => PromptTextOf(request) == Const.RefusedActionContinuationPrompt
            ? Reply(request, "Этот файл мне читать нельзя.")
            : [AcpWire.MessageChunk("Сейчас посмотрю."), permissionRequest, AcpWire.Result(request, EndTurn)]);
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        var result = await pool.PromptAsync(ChatId, "что в win.ini?", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo("Сейчас посмотрю.\n\nЭтот файл мне читать нельзя."));
            Assert.That(result.EndedOnRefusal, Is.False);
            Assert.That(PromptsSentTo(agy.Processes[0]), Is.EqualTo(new[] { "что в win.ini?", Const.RefusedActionContinuationPrompt }));
        });
    }

    /// <summary>
    /// The agent may answer a continuation with another action that is refused. The pool does
    /// not keep asking: the turn is over after two continuations, with whatever it produced.
    /// </summary>
    [Test]
    public async Task PromptAsync_StopsContinuing_WhenAgyKeepsEndingTheTurnOnRefusals()
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var agy = new ScriptedAgy((_, request) => [permissionRequest, AcpWire.Result(request, EndTurn)]);
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        var result = await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.Empty);
            Assert.That(result.EndedOnRefusal, Is.True);
            Assert.That(PromptsSentTo(agy.Processes[0]), Has.Length.EqualTo(3));
            Assert.That(agy.Processes[0].IsAlive, Is.True);
        });
    }

    /// <summary>
    /// A continuation the agent answers with nothing leaves the turn ended on the refusal: it
    /// is continued again, and still counts as refused when the continuations run out.
    /// </summary>
    [Test]
    public async Task PromptAsync_ContinuesAgain_WhenTheAgentAnswersAContinuationWithNothing()
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var agy = new ScriptedAgy((_, request) => PromptTextOf(request) == Const.RefusedActionContinuationPrompt
            ? [AcpWire.Result(request, EndTurn)]
            : [permissionRequest, AcpWire.Result(request, EndTurn)]);
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        var result = await pool.PromptAsync(ChatId, "что в win.ini?", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.Empty);
            Assert.That(result.EndedOnRefusal, Is.True);
            Assert.That(PromptsSentTo(agy.Processes[0]), Has.Length.EqualTo(3));
        });
    }

    /// <summary>
    /// agy failing the continuation (here: out of quota) does not undo what the agent said
    /// before the refusal: the reply so far is delivered, and nothing starts over on the
    /// fallback model - the rule <see cref="AgyErrorNotice"/> applies within one prompt.
    /// </summary>
    [Test]
    public async Task PromptAsync_DeliversTheReplySoFar_WhenAgyFailsTheContinuation()
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        var agy = new ScriptedAgy((_, request) => PromptTextOf(request) == Const.RefusedActionContinuationPrompt
            ? [quotaNotice, AcpWire.Result(request, EndTurn)]
            : [AcpWire.MessageChunk("Сейчас посмотрю."), permissionRequest, AcpWire.Result(request, EndTurn)]);
        await using var pool = CreatePool(agy, new FakeTimeProvider(), fallbackModel: FallbackModel);

        var result = await pool.PromptAsync(ChatId, "что в win.ini?", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo("Сейчас посмотрю."));
            Assert.That(agy.Processes, Has.Count.EqualTo(1));
            Assert.That(agy.Processes[0].IsAlive, Is.True);
        });
    }

    /// <summary>
    /// With nothing said before the refusal there is no reply to keep: the failed
    /// continuation fails the turn like any other failed prompt, fallback model included.
    /// </summary>
    [Test]
    public async Task PromptAsync_FailsTheTurn_WhenAgyFailsTheContinuationOfASilentTurn()
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        var agy = new ScriptedAgy((process, request) => (process, PromptTextOf(request) == Const.RefusedActionContinuationPrompt) switch
        {
            (0, false) => [permissionRequest, AcpWire.Result(request, EndTurn)],
            (0, true) => [quotaNotice, AcpWire.Result(request, EndTurn)],
            _ => Reply(request, "ok"),
        });
        await using var pool = CreatePool(agy, new FakeTimeProvider(), fallbackModel: FallbackModel);

        var result = await pool.PromptAsync(ChatId, "что в win.ini?", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo("ok"));
            Assert.That(agy.Processes, Has.Count.EqualTo(2));
            Assert.That(ModelsSelectedBy(agy.Processes[1]), Is.EqualTo(new[] { FallbackModel }));
        });
    }

    [Test]
    public async Task PromptAsync_DoesNotContinueATurnThatHasUsedUpItsBudget()
    {
        const int budgetSeconds = 60;
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var time = new FakeTimeProvider();
        var agy = new ScriptedAgy((_, request) =>
        {
            time.Advance(TimeSpan.FromSeconds(budgetSeconds));
            return [permissionRequest, AcpWire.Result(request, EndTurn)];
        });
        await using var pool = CreatePool(agy, time, promptTimeoutSeconds: budgetSeconds);

        var result = await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.EndedOnRefusal, Is.True);
            Assert.That(PromptsSentTo(agy.Processes[0]), Has.Length.EqualTo(1));
        });
    }

    [Test]
    public async Task PromptAsync_FailsWithTheQuotaError_AndDropsTheSession_WithoutAFallbackModel()
    {
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        var agy = new ScriptedAgy((process, request) => process == 0
            ? [quotaNotice, AcpWire.Result(request, EndTurn)]
            : Reply(request, "ok"));
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        var exception = Assert.ThrowsAsync<AgyTurnFailedException>(() => pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None));
        var retry = await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(exception.IsQuotaError, Is.True);
            Assert.That(agy.Processes, Has.Count.EqualTo(2));
            Assert.That(agy.Processes[0].IsAlive, Is.False);
            Assert.That(retry.Text, Is.EqualTo("ok"));
            Assert.That(ModelsSelectedBy(agy.Processes[1]), Is.EqualTo(new[] { ChatModel }));
        });
    }

    /// <summary>
    /// A blocked turn is not a failure to retry, on the fallback model or otherwise: it returns
    /// the error at once, and the next prompt starts a conversation without what was blocked.
    /// </summary>
    [Test]
    public async Task PromptAsync_ReturnsTheErrorAndDropsTheSession_WhenTheSafetyFiltersBlockTheTurn()
    {
        const string error = "⚠ agent executor error: A response attempt was blocked by content safety filters.\nOutput retries exhausted after 4 attempts";
        var agy = new ScriptedAgy((process, request) => process == 0
            ? Reply(request, $"\n{error}\n")
            : Reply(request, "ok"));
        await using var pool = CreatePool(agy, new FakeTimeProvider(), fallbackModel: FallbackModel);

        var blocked = await pool.PromptAsync(ChatId, "нехорошее слово", NoOutput, CancellationToken.None);
        var processesAfterTheBlock = agy.Processes.Count;
        var next = await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(blocked, Is.EqualTo(new AcpPromptResult(error, TimedOut: false, ContextPoisoned: true)));
            Assert.That(processesAfterTheBlock, Is.EqualTo(1));
            Assert.That(PromptsSentTo(agy.Processes[0]), Has.Length.EqualTo(1));
            Assert.That(agy.Processes[0].IsAlive, Is.False);
            Assert.That(next, Is.EqualTo(new AcpPromptResult("ok", TimedOut: false)));
            Assert.That(ModelsSelectedBy(agy.Processes[1]), Is.EqualTo(new[] { ChatModel }));
        });
    }

    /// <summary>
    /// A block in the continuation of a refused turn poisons the session all the same, also
    /// when the agent had already said something.
    /// </summary>
    [Test]
    public async Task PromptAsync_DropsTheSession_WhenTheSafetyFiltersBlockTheContinuation()
    {
        const string error = "⚠ A response attempt was blocked by content safety filters.";
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var agy = new ScriptedAgy((_, request) => PromptTextOf(request) == Const.RefusedActionContinuationPrompt
            ? Reply(request, $"\n{error}\n")
            : [AcpWire.MessageChunk("Сейчас посмотрю."), permissionRequest, AcpWire.Result(request, EndTurn)]);
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        var result = await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(new AcpPromptResult($"Сейчас посмотрю.\n\n{error}", TimedOut: false, ContextPoisoned: true)));
            Assert.That(agy.Processes[0].IsAlive, Is.False);
        });
    }

    [Test]
    public async Task PromptAsync_ThrowsTurnTimeout_AndDropsTheSession_WhenAgyDoesNotEndTheCancelledTurn()
    {
        var agy = new ScriptedAgy(static (_, _) => []);
        var time = new FakeTimeProvider();
        await using var pool = CreatePool(agy, time, promptTimeoutSeconds: 5);

        var turn = pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
        for (var second = 0; second < 600 && !turn.IsCompleted; second++)
        {
            await AdvanceAsync(time, TimeSpan.FromSeconds(1));
        }

        Assert.Multiple(() =>
        {
            Assert.ThrowsAsync<AgyTurnTimeoutException>(() => turn);
            Assert.That(agy.Processes[0].SentMethods, Does.Contain("session/cancel"));
            Assert.That(agy.Processes[0].IsAlive, Is.False);
        });
    }

    [Test]
    public async Task IdleSweep_DisposesTheSessionOfAChatThatHasGoneIdle()
    {
        var agy = new ScriptedAgy(static (_, request) => Reply(request, "ok"));
        var time = new FakeTimeProvider();
        await using var pool = CreatePool(agy, time, idleTimeoutMinutes: 30);

        await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
        await AdvanceAsync(time, TimeSpan.FromMinutes(29));
        var aliveWithinTheTimeout = agy.Processes[0].IsAlive;
        await AdvanceAsync(time, TimeSpan.FromMinutes(3));
        var aliveAfterTheTimeout = agy.Processes[0].IsAlive;
        await pool.PromptAsync(ChatId, "hi again", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(aliveWithinTheTimeout, Is.True);
            Assert.That(aliveAfterTheTimeout, Is.False);
            Assert.That(agy.Processes, Has.Count.EqualTo(2));
            Assert.That(agy.Processes[1].IsAlive, Is.True);
        });
    }

    [Test]
    public async Task IdleSweep_KeepsTheSessionOfAChatThatKeepsTalking()
    {
        var agy = new ScriptedAgy(static (_, request) => Reply(request, "ok"));
        var time = new FakeTimeProvider();
        await using var pool = CreatePool(agy, time, idleTimeoutMinutes: 30);

        for (var prompt = 0; prompt < 5; prompt++)
        {
            await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
            await AdvanceAsync(time, TimeSpan.FromMinutes(20));
        }

        Assert.Multiple(() =>
        {
            Assert.That(agy.Processes, Has.Count.EqualTo(1));
            Assert.That(agy.Processes[0].IsAlive, Is.True);
        });
    }

    [Test]
    public async Task IdleSweep_IsOff_WhenTheIdleTimeoutIsDisabled()
    {
        var agy = new ScriptedAgy(static (_, request) => Reply(request, "ok"));
        var time = new FakeTimeProvider();
        await using var pool = CreatePool(agy, time, idleTimeoutMinutes: 0);

        await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
        await AdvanceAsync(time, TimeSpan.FromDays(2));

        Assert.That(agy.Processes[0].IsAlive, Is.True);
    }

    [Test]
    public async Task ResetAsync_DisposesTheSession_SoTheNextPromptStartsAFreshOne()
    {
        var agy = new ScriptedAgy(static (_, request) => Reply(request, "ok"));
        await using var pool = CreatePool(agy, new FakeTimeProvider());

        await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);
        await pool.ResetAsync(ChatId);
        await pool.PromptAsync(ChatId, "hi", NoOutput, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(agy.Processes, Has.Count.EqualTo(2));
            Assert.That(agy.Processes[0].IsAlive, Is.False);
            Assert.That(agy.Processes[1].IsAlive, Is.True);
        });
    }

    private const string EndTurn = """{"stopReason":"end_turn"}""";

    private static string[] Reply(JsonElement request, string text) => [AcpWire.MessageChunk(text), AcpWire.Result(request, EndTurn)];

    private static string? PromptTextOf(JsonElement request) => request.GetProperty("params").GetProperty("prompt")[0].GetProperty("text").GetString();

    private static string?[] PromptsSentTo(ScriptedAcpTransport process)
    {
        return [.. process.Sent.Where(static message => AcpWire.MethodOf(message) == Prompt).Select(PromptTextOf)];
    }

    private static string?[] ModelsSelectedBy(ScriptedAcpTransport process)
    {
        return
        [
            .. process.Sent
                .Where(static message => AcpWire.MethodOf(message) == SetConfigOption
                                         && message.GetProperty("params").GetProperty("configId").GetString() == "model")
                .Select(static message => message.GetProperty("params").GetProperty("value").GetString()),
        ];
    }

    /// <summary>
    /// Moves the fake clock in one-minute steps (or one step, for less than a minute), yielding
    /// in between so that whatever a timer started gets to run.
    /// </summary>
    private static async Task AdvanceAsync(FakeTimeProvider time, TimeSpan duration)
    {
        var step = duration < TimeSpan.FromMinutes(1) ? duration : TimeSpan.FromMinutes(1);
        for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += step)
        {
            time.Advance(step);
            await Task.Yield();
        }
    }

    private static AcpSessionPool CreatePool(
        ScriptedAgy agy,
        FakeTimeProvider time,
        string? fallbackModel = null,
        int promptTimeoutSeconds = 300,
        int idleTimeoutMinutes = 180)
    {
        var options = new PacosOptions
        {
            TelegramBotApiKey = "123456:test-token",
            AllowedChatIds = [ChatId, OtherChatId],
            ChatModel = ChatModel,
            FallbackChatModel = fallbackModel,
            PromptTimeoutSeconds = promptTimeoutSeconds,
            SessionIdleTimeoutMinutes = idleTimeoutMinutes,
            WorkingDirectoryRoot = Path.Combine(TestContext.CurrentContext.WorkDirectory, "acp-pool-tests", Guid.NewGuid().ToString("N")),
        };

        return new AcpSessionPool(NullLogger<AcpSessionPool>.Instance, Options.Create(options), time, agy.Start);
    }
}
