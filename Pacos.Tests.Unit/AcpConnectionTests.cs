using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AcpConnectionTests
{
    private const string Prompt = "session/prompt";
    private const string Cancel = "session/cancel";
    private const string EndTurn = """{"stopReason":"end_turn"}""";

    private static readonly AgyTurnTimeouts Timeouts = AgyTurnTimeouts.FromBudget(300);
    private static readonly string[] InitializeOnly = ["initialize"];

    private static readonly string[] LogOfTheCapturedFileMoves =
    [
        """agy move_file succeeded: {"fileName":"cat.png","sourceDirectory":"/home/agent/brain","targetDirectory":"/tmp/pacos-agy/123/output"} -> Moved 'cat.png' to '/tmp/pacos-agy/123/output/cat.png'.""",
        "agy tool call failed: MCP Tool move_file",
        """agy move_file failed: {"fileName":"missing.png","sourceDirectory":"/home/agent/brain","targetDirectory":"/tmp/pacos-agy/123/output"} -> An error occurred invoking 'move_file': Source file '/home/agent/brain/missing.png' does not exist.""",
    ];

    [Test]
    public async Task InitializeAsync_AdvertisesNoClientCapabilities()
    {
        await using var transport = new ScriptedAcpTransport(static request => [AcpWire.Result(request, """{"protocolVersion":1}""")]);
        await using var connection = Connect(transport);

        await connection.InitializeAsync(CancellationToken.None);

        var capabilities = transport.Sent[0].GetProperty("params").GetProperty("clientCapabilities");
        Assert.Multiple(() =>
        {
            Assert.That(transport.SentMethods, Is.EqualTo(InitializeOnly));
            Assert.That(capabilities.GetProperty("fs").GetProperty("readTextFile").GetBoolean(), Is.False);
            Assert.That(capabilities.GetProperty("fs").GetProperty("writeTextFile").GetBoolean(), Is.False);
            Assert.That(capabilities.GetProperty("terminal").GetBoolean(), Is.False);
        });
    }

    [Test]
    public async Task InitializeAsync_RejectsAnotherProtocolVersion()
    {
        await using var transport = new ScriptedAcpTransport(static request => [AcpWire.Result(request, """{"protocolVersion":2}""")]);
        await using var connection = Connect(transport);

        Assert.ThrowsAsync<AcpException>(() => connection.InitializeAsync(CancellationToken.None));
    }

    [Test]
    public async Task NewSessionAsync_ParsesTheCapturedSessionNewResult()
    {
        var captured = AcpWire.ReadCapture("session_new_result.json");
        await using var transport = new ScriptedAcpTransport(request => [AcpWire.Result(request, captured)]);
        await using var connection = Connect(transport);

        var session = await connection.NewSessionAsync("/work/123", CancellationToken.None);

        var request = transport.Sent[0].GetProperty("params");
        Assert.Multiple(() =>
        {
            Assert.That(session.SessionId, Is.EqualTo(AcpWire.SessionId));
            Assert.That(session.CurrentModeId, Is.EqualTo("default"));
            Assert.That(session.ModelOptionId, Is.EqualTo("model"));
            Assert.That(session.AvailableModels, Has.Count.EqualTo(20));
            Assert.That(session.AvailableModels, Does.Contain(new AcpModelInfo("gemini-4-hydrogen-high", "Gemini 4 Hydrogen (High)")));
            Assert.That(request.GetProperty("cwd").GetString(), Is.EqualTo("/work/123"));
            Assert.That(request.GetProperty("mcpServers").GetArrayLength(), Is.Zero);
        });
    }

    [Test]
    public async Task SetConfigOptionAsync_SendsTheStandardRequest_AndSurfacesTheJsonRpcErrorCode()
    {
        await using var transport = new ScriptedAcpTransport(static request => [AcpWire.Error(request, -32602, "Unknown model ID: no-such-model")]);
        await using var connection = Connect(transport);

        var exception = Assert.ThrowsAsync<AcpException>(() =>
            connection.SetConfigOptionAsync(AcpWire.SessionId, "model", "no-such-model", CancellationToken.None));

        var request = transport.Sent[0];
        Assert.Multiple(() =>
        {
            Assert.That(AcpWire.MethodOf(request), Is.EqualTo("session/set_config_option"));
            Assert.That(request.GetProperty("params").GetProperty("sessionId").GetString(), Is.EqualTo(AcpWire.SessionId));
            Assert.That(request.GetProperty("params").GetProperty("configId").GetString(), Is.EqualTo("model"));
            Assert.That(request.GetProperty("params").GetProperty("value").GetString(), Is.EqualTo("no-such-model"));
            Assert.That(exception.Code, Is.EqualTo(-32602));
            Assert.That(exception.IsInvalidParams, Is.True);
            Assert.That(exception.Message, Does.Contain("Unknown model ID: no-such-model"));
        });
    }

    /// <summary>
    /// The per-model list agy adds to <c>session/new</c> is not part of ACP; without it the
    /// models still have to be known, from the model option the protocol defines.
    /// </summary>
    [Test]
    public async Task NewSessionAsync_ReadsTheModelsFromTheModelOption_WithoutTheNonStandardList()
    {
        const string result = """
            {"sessionId":"s-1","configOptions":[
              {"id":"mode","name":"Mode","category":"mode","type":"select","currentValue":"default","options":[{"value":"default","name":"Default"}]},
              {"id":"llm","name":"Model","category":"model","type":"select","currentValue":"gemini-4-neon","options":[{"value":"gemini-4-neon","name":"Gemini 4 Neon"},{"value":"claude-sonnet-5-5","name":"Claude Sonnet 5.5"}]}
            ]}
            """;
        await using var transport = new ScriptedAcpTransport(request => [AcpWire.Result(request, result.ReplaceLineEndings(string.Empty))]);
        await using var connection = Connect(transport);

        var session = await connection.NewSessionAsync("/work/123", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(session.ModelOptionId, Is.EqualTo("llm"));
            Assert.That(session.CurrentModeId, Is.Null);
            Assert.That(session.AvailableModels, Is.EqualTo(new[]
            {
                new AcpModelInfo("gemini-4-neon", "Gemini 4 Neon"),
                new AcpModelInfo("claude-sonnet-5-5", "Claude Sonnet 5.5"),
            }));
        });
    }

    [Test]
    public async Task PromptAsync_ReturnsTheAgentMessagesAndIgnoresThoughts()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ?
            [
                AcpWire.ThoughtChunk("thinking about it"),
                AcpWire.MessageChunk("Сейчас "),
                AcpWire.MessageChunk("посмотрю."),
                AcpWire.Update("""{"sessionUpdate":"tool_call","toolCallId":"call-1","title":"web_search"}"""),
                AcpWire.MessageChunk(" Готово.", "step-3"),
                AcpWire.Update("""{"sessionUpdate":"usage_update","used":10,"size":1048576}"""),
                AcpWire.Result(request, EndTurn),
            ]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "привет", Timeouts, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo("Сейчас посмотрю. Готово."));
            Assert.That(result.TimedOut, Is.False);
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { Prompt }));
            Assert.That(
                transport.Sent[0].GetProperty("params").GetProperty("prompt")[0].GetProperty("text").GetString(),
                Is.EqualTo("привет"));
        });
    }

    /// <summary>
    /// A turn the way agy 1.5.30 runs it when the agent has a subagent draw an image, as it
    /// came to a chat: what the agent says while it waits is a message like the reply, and
    /// ended up in front of it.
    /// </summary>
    [Test]
    public async Task PromptAsync_LeavesOutWhatTheAgentSaidWhileWaitingForASubagent()
    {
        var subagentLaunch = AcpWire.ReadCapture("subagent_tool_call.json");
        await using var transport = new ScriptedAcpTransport(request => AcpWire.MethodOf(request) == Prompt
            ?
            [
                subagentLaunch,
                AcpWire.ToolCallUpdate("completed"),
                AcpWire.MessageChunk("I've launched the `image-generator` subagent. ", "step-3"),
                AcpWire.MessageChunk("Waiting for its result.", "step-3"),
                AcpWire.ToolCall("MCP Tool move_file"),
                AcpWire.MessageChunk("\n\nТеперь всё ", "step-6"),
                AcpWire.MessageChunk("по канону.", "step-6"),
                AcpWire.Result(request, EndTurn),
            ]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "нарисуй", Timeouts, CancellationToken.None);

        Assert.That(result.Text, Is.EqualTo("\n\nТеперь всё по канону."));
    }

    /// <summary>
    /// The two ways a file move ends, as captured from agy 1.5.30. The log has to say what was
    /// moved where either way: a move into the wrong directory succeeds like any other.
    /// </summary>
    [Test]
    public async Task PromptAsync_LogsWhatEveryFileMoveWasAskedAndAnswered()
    {
        var moved = AcpWire.ReadCapture("move_file_completed.json");
        var refused = AcpWire.ReadCapture("move_file_failed.json");
        await using var transport = new ScriptedAcpTransport(request => AcpWire.MethodOf(request) == Prompt
            ? [moved, refused, AcpWire.MessageChunk("ok"), AcpWire.Result(request, EndTurn)]
            : []);
        var logger = new RecordingLogger();
        await using var connection = Connect(transport, logger: logger);

        await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(logger.MessagesAt(LogLevel.Information), Is.EqualTo(LogOfTheCapturedFileMoves));
    }

    [Test]
    public async Task PromptAsync_DropsTextReceivedBetweenTurns()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ? [AcpWire.MessageChunk("reply"), AcpWire.Result(request, EndTurn)]
            : []);
        await using var connection = Connect(transport);

        await transport.ReceiveAsync(AcpWire.MessageChunk("a background task woke the agent"));
        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(result.Text, Is.EqualTo("reply"));
    }

    /// <summary>
    /// The reply ends where the prompt's response arrives: whatever agy sends next is read
    /// before the caller gets to collect the reply, and must not end up in it.
    /// </summary>
    [Test]
    public async Task PromptAsync_LeavesOutTextThatFollowsThePromptResponse()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ? [AcpWire.MessageChunk("reply"), AcpWire.Result(request, EndTurn), AcpWire.MessageChunk("a background task woke the agent", "step-9")]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(result.Text, Is.EqualTo("reply"));
    }

    [Test]
    public async Task PromptAsync_StillRecognizesAFailedTurn_WhenTextFollowsThePromptResponse()
    {
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        await using var transport = new ScriptedAcpTransport(request => AcpWire.MethodOf(request) == Prompt
            ? [quotaNotice, AcpWire.Result(request, EndTurn), AcpWire.MessageChunk("a background task woke the agent", "step-9")]
            : []);
        await using var connection = Connect(transport);

        var exception = Assert.ThrowsAsync<AgyTurnFailedException>(() => connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None));

        Assert.That(exception.IsQuotaError, Is.True);
    }

    /// <summary>
    /// agy 1.5.28 reports an exhausted quota as an ordinary reply; the captured one must come
    /// out as a quota error, or the fallback model would never be tried.
    /// </summary>
    [Test]
    public async Task PromptAsync_ThrowsAQuotaError_ForTheCapturedQuotaNotice()
    {
        var quotaNotice = AcpWire.ReadCapture("quota_notice_update.json");
        await using var transport = new ScriptedAcpTransport(request => AcpWire.MethodOf(request) == Prompt
            ? [quotaNotice, AcpWire.Result(request, EndTurn)]
            : []);
        await using var connection = Connect(transport);

        var exception = Assert.ThrowsAsync<AgyTurnFailedException>(() => connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception.IsQuotaError, Is.True);
            Assert.That(exception.Message, Does.Contain("Individual quota reached"));
            Assert.That(exception.Message, Does.Not.Contain("⚠"));
        });
    }

    /// <summary>
    /// A warning the model wrote is a reply like any other: treated as a failed turn it would
    /// cost the chat its session and be retried instead of delivered.
    /// </summary>
    [Test]
    public async Task PromptAsync_ReturnsAReplyThatOpensWithAWarningSign()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ? [AcpWire.MessageChunk("⚠ Не запускайте "), AcpWire.MessageChunk("эту команду: она удалит данные."), AcpWire.Result(request, EndTurn)]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(result.Text, Is.EqualTo("⚠ Не запускайте эту команду: она удалит данные."));
    }

    [Test]
    public async Task PromptAsync_KeepsAReplyThatEndsWithAnErrorNotice()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ?
            [
                AcpWire.MessageChunk("Половина ответа."),
                AcpWire.MessageChunk("\n⚠ Individual quota reached.\n", "step-2"),
                AcpWire.Result(request, EndTurn),
            ]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(result.Text, Does.StartWith("Половина ответа."));
    }

    [Test]
    public async Task PromptAsync_DeniesPermissionRequestsWithTheOneTimeRejectOption()
    {
        const string permissionRequest = """
            {"jsonrpc":"2.0","id":"perm-1","method":"session/request_permission","params":{"sessionId":"s","toolCall":{"toolCallId":"call-1","title":"rm -rf /","kind":"execute"},"options":[{"optionId":"allow-always","name":"Always allow","kind":"allow_always"},{"optionId":"allow-once","name":"Allow","kind":"allow_once"},{"optionId":"reject-once","name":"Deny","kind":"reject_once"},{"optionId":"reject-always","name":"Always deny","kind":"reject_always"}]}}
            """;
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ? [permissionRequest.Trim(), AcpWire.MessageChunk("Не вышло."), AcpWire.Result(request, EndTurn)]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        var answer = transport.Sent.Single(static message => message.TryGetProperty("result", out _));
        var outcome = answer.GetProperty("result").GetProperty("outcome");
        Assert.Multiple(() =>
        {
            Assert.That(answer.GetProperty("id").GetString(), Is.EqualTo("perm-1"));
            Assert.That(outcome.GetProperty("outcome").GetString(), Is.EqualTo("selected"));
            Assert.That(outcome.GetProperty("optionId").GetString(), Is.EqualTo("reject-once"));
            Assert.That(result.Text, Is.EqualTo("Не вышло."));
        });
    }

    /// <summary>
    /// What agy 1.5.30 sends when Pacos refuses a permission request: the tool call fails and
    /// the turn ends at once, without another word from the agent.
    /// </summary>
    [Test]
    public async Task PromptAsync_ReportsATurnAgyEndedOnARefusedPermissionRequest()
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        await using var transport = new ScriptedAcpTransport(request => AcpWire.MethodOf(request) == Prompt
            ?
            [
                AcpWire.MessageChunk("Сейчас посмотрю."),
                AcpWire.ToolCall("File win.ini"),
                permissionRequest,
                AcpWire.ToolCallUpdate("in_progress"),
                AcpWire.ToolCallUpdate("failed"),
                AcpWire.Result(request, EndTurn),
            ]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        var outcome = transport.Sent.Single(static message => message.TryGetProperty("result", out _)).GetProperty("result").GetProperty("outcome");
        Assert.Multiple(() =>
        {
            Assert.That(outcome.GetProperty("optionId").GetString(), Is.EqualTo("deny"));
            Assert.That(result.EndedOnRefusal, Is.True);
            Assert.That(result.TimedOut, Is.False);
            Assert.That(result.Text, Is.EqualTo("Сейчас посмотрю."));
        });
    }

    /// <summary>
    /// A refusal the agent has got over is no reason to take the turn up again: anything it
    /// does after the refusal shows that agy did not end the turn there.
    /// </summary>
    [TestCase("agent_message_chunk")]
    [TestCase("agent_thought_chunk")]
    [TestCase("tool_call")]
    public async Task PromptAsync_DoesNotReportARefusal_OnceTheAgentHasGoneOn(string nextUpdate)
    {
        var permissionRequest = AcpWire.ReadCapture("permission_request.json");
        var goingOn = nextUpdate switch
        {
            "agent_message_chunk" => AcpWire.MessageChunk("Не вышло."),
            "agent_thought_chunk" => AcpWire.ThoughtChunk("The read was refused."),
            _ => AcpWire.ToolCall("Search the web"),
        };
        await using var transport = new ScriptedAcpTransport(request => AcpWire.MethodOf(request) == Prompt
            ? [permissionRequest, AcpWire.ToolCallUpdate("failed"), goingOn, AcpWire.Result(request, EndTurn)]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(result.EndedOnRefusal, Is.False);
    }

    [Test]
    public async Task UnsupportedAgentRequest_IsAnsweredWithMethodNotFound()
    {
        await using var transport = new ScriptedAcpTransport(static _ => []);
        await using var connection = Connect(transport);

        await transport.ReceiveAsync("""{"jsonrpc":"2.0","id":7,"method":"fs/read_text_file","params":{"path":"/etc/passwd"}}""");

        var answer = transport.Sent.Single();
        Assert.Multiple(() =>
        {
            Assert.That(answer.GetProperty("id").GetInt32(), Is.EqualTo(7));
            Assert.That(answer.GetProperty("error").GetProperty("code").GetInt32(), Is.EqualTo(-32601));
            Assert.That(answer.TryGetProperty("result", out _), Is.False);
        });
    }

    [Test]
    public async Task MalformedLine_DoesNotBreakTheConnection()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) == Prompt
            ? ["not json at all", "[1,2,3]", AcpWire.MessageChunk("ok"), AcpWire.Result(request, EndTurn)]
            : []);
        await using var connection = Connect(transport);

        var result = await connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);

        Assert.That(result.Text, Is.EqualTo("ok"));
    }

    [Test]
    public async Task PromptAsync_CancelsTheTurnAtItsDeadline_AndReturnsThePartialReply()
    {
        JsonElement? prompt = null;
        await using var transport = new ScriptedAcpTransport(request =>
        {
            switch (AcpWire.MethodOf(request))
            {
                case Prompt:
                    prompt = request;
                    return [AcpWire.MessageChunk("Первая половина")];
                case Cancel when prompt is { } pending:
                    return [AcpWire.Result(pending, """{"stopReason":"cancelled"}""")];
                default:
                    return [];
            }
        });
        var time = new FakeTimeProvider();
        await using var connection = Connect(transport, time);

        var turn = connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);
        time.Advance(Timeouts.Turn - TimeSpan.FromSeconds(1));
        var methodsBeforeTheDeadline = transport.SentMethods;
        await AdvanceUntilCompletedAsync(turn, time);
        var result = await turn;

        Assert.Multiple(() =>
        {
            Assert.That(methodsBeforeTheDeadline, Is.EqualTo(new[] { Prompt }));
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { Prompt, Cancel }));
            Assert.That(transport.Sent[1].GetProperty("params").GetProperty("sessionId").GetString(), Is.EqualTo(AcpWire.SessionId));
            Assert.That(transport.Sent[1].TryGetProperty("id", out _), Is.False);
            Assert.That(result.Text, Is.EqualTo("Первая половина"));
            Assert.That(result.TimedOut, Is.True);
        });
    }

    /// <summary>
    /// An error in answer to the cancelled turn must not surface as an <see cref="AcpException"/>:
    /// the retry policy would rerun a turn that has already used up its budget.
    /// </summary>
    [Test]
    public async Task PromptAsync_TreatsAnErrorAfterCancelAsATimedOutTurn()
    {
        JsonElement? prompt = null;
        await using var transport = new ScriptedAcpTransport(request =>
        {
            switch (AcpWire.MethodOf(request))
            {
                case Prompt:
                    prompt = request;
                    return [];
                case Cancel when prompt is { } pending:
                    return [AcpWire.Error(pending, -32603, "internal error")];
                default:
                    return [];
            }
        });
        var time = new FakeTimeProvider();
        await using var connection = Connect(transport, time);

        var turn = connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);
        await AdvanceUntilCompletedAsync(turn, time);
        var result = await turn;

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.Empty);
            Assert.That(result.TimedOut, Is.True);
        });
    }

    /// <summary>
    /// The same goes for a cancel that could not even be sent: the budget is spent, and an
    /// <see cref="AcpException"/> here would have the retry policy run the turn again.
    /// </summary>
    [Test]
    public async Task PromptAsync_TreatsAFailedCancelSendAsATimedOutTurn()
    {
        await using var transport = new ScriptedAcpTransport(static request => AcpWire.MethodOf(request) switch
        {
            Prompt => [AcpWire.MessageChunk("Первая половина")],
            Cancel => throw new IOException("The pipe is being closed."),
            _ => [],
        });
        var time = new FakeTimeProvider();
        await using var connection = Connect(transport, time);

        var turn = connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);
        await AdvanceUntilCompletedAsync(turn, time);
        var result = await turn;

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo("Первая половина"));
            Assert.That(result.TimedOut, Is.True);
        });
    }

    /// <summary>
    /// An agy that has stopped reading its input blocks the writes to it. The cancel is one
    /// of them, so the grace period has to cover sending it, not only waiting for its effect.
    /// </summary>
    [Test]
    public async Task PromptAsync_ThrowsTimeout_WhenTheCancelCannotBeSentWithinTheGracePeriod()
    {
        await using var transport = new ScriptedAcpTransport(static _ => [])
        {
            BlocksSend = static message => AcpWire.MethodOf(message) == Cancel,
        };
        var time = new FakeTimeProvider();
        await using var connection = Connect(transport, time);

        var turn = connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);
        time.Advance(Timeouts.Turn);
        await WaitUntilAsync(() => transport.SentMethods.Contains(Cancel));
        time.Advance(Timeouts.CancelGrace - TimeSpan.FromSeconds(1));
        await SettleAsync();
        var endedWithinTheGracePeriod = turn.IsCompleted;
        time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => turn.IsCompleted);

        Assert.Multiple(() =>
        {
            Assert.That(endedWithinTheGracePeriod, Is.False);
            Assert.ThrowsAsync<TimeoutException>(() => turn);
        });
    }

    [Test]
    public async Task PromptAsync_ThrowsTimeout_WhenThePromptItselfCannotBeSent()
    {
        await using var transport = new ScriptedAcpTransport(static _ => [])
        {
            BlocksSend = static _ => true,
        };
        var time = new FakeTimeProvider();
        await using var connection = Connect(transport, time);

        var turn = connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);
        time.Advance(Timeouts.Turn - TimeSpan.FromSeconds(1));
        await SettleAsync();
        var methodsBeforeTheDeadline = transport.SentMethods;
        time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => transport.SentMethods.Contains(Cancel));
        time.Advance(Timeouts.CancelGrace);
        await WaitUntilAsync(() => turn.IsCompleted);

        Assert.Multiple(() =>
        {
            Assert.That(methodsBeforeTheDeadline, Is.EqualTo(new[] { Prompt }));
            Assert.ThrowsAsync<TimeoutException>(() => turn);
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { Prompt, Cancel }));
        });
    }

    [Test]
    public async Task PromptAsync_ThrowsTimeout_WhenAgyDoesNotEndTheCancelledTurn()
    {
        await using var transport = new ScriptedAcpTransport(static _ => []);
        var time = new FakeTimeProvider();
        await using var connection = Connect(transport, time);

        var turn = connection.PromptAsync(AcpWire.SessionId, "hi", Timeouts, CancellationToken.None);
        await AdvanceUntilCompletedAsync(turn, time);

        Assert.Multiple(() =>
        {
            Assert.ThrowsAsync<TimeoutException>(() => turn);
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { Prompt, Cancel }));
            Assert.That(time.GetUtcNow() - time.Start, Is.GreaterThanOrEqualTo(Timeouts.Watchdog));
        });
    }

    [Test]
    public async Task PendingRequest_Fails_WhenAgyExits()
    {
        await using var transport = new ScriptedAcpTransport(static _ => []);
        await using var connection = Connect(transport);

        var request = connection.NewSessionAsync("/work/123", CancellationToken.None);
        transport.Close();

        Assert.Multiple(() =>
        {
            Assert.ThrowsAsync<AcpException>(() => request);
            Assert.That(connection.IsAlive, Is.False);
            Assert.ThrowsAsync<AcpException>(() => connection.NewSessionAsync("/work/123", CancellationToken.None));
        });
    }

    private static AcpConnection Connect(ScriptedAcpTransport transport, TimeProvider? timeProvider = null, ILogger? logger = null)
    {
        var connection = new AcpConnection(logger ?? NullLogger.Instance, transport, timeProvider ?? new FakeTimeProvider());
        connection.Start();
        return connection;
    }

    /// <summary>
    /// Moves the fake clock forward until the turn is over. In steps, with a yield in between,
    /// because the connection arms its second timer only after reacting to the first one.
    /// </summary>
    private static async Task AdvanceUntilCompletedAsync(Task turn, FakeTimeProvider time)
    {
        for (var step = 0; step < 10_000 && !turn.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        Assert.That(turn.IsCompleted, Is.True, "the turn did not end");
    }

    /// <summary>
    /// Yields until the connection, which reacts to a timer on other threads, has got to the
    /// expected state. Without touching the clock, so the deadlines stay exact.
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var spin = 0; spin < 1_000_000 && !condition(); spin++)
        {
            await Task.Yield();
        }

        Assert.That(condition(), Is.True, "the expected state was not reached");
    }

    /// <summary>
    /// Gives whatever a timer may have started a chance to run, for checking that nothing did.
    /// </summary>
    private static async Task SettleAsync()
    {
        for (var spin = 0; spin < 200; spin++)
        {
            await Task.Yield();
        }
    }
}
