using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Pacos.Services;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class TelegramWebhookRegistrarTests
{
    private static readonly Uri WebhookUrl = new("https://pacos.example.com/telegram/webhook");
    private static readonly UpdateType[] AllowedUpdates = [UpdateType.Message];
    private static readonly TimeSpan RegistrationTimeout = TimeSpan.FromSeconds(10);

    private static readonly TestCaseData[] BotApiOutageFailures =
    [
        new TestCaseData(new ApiRequestException("Bad Gateway", 502)).SetArgDisplayNames("502 Bad Gateway"),
        new TestCaseData(new RequestException("Bot API Service Failure: TimeoutRejectedException")).SetArgDisplayNames("request timeout"),
    ];

    [Test]
    public async Task RegisterAsync_RegistersTheUrlWithTheSecretOnASingleConnection()
    {
        using var stopHost = new CancellationTokenSource();
        var client = new ScriptedTelegramBotClient(stopHost);
        var secret = new TelegramWebhookSecret();

        await CreateRegistrar(client, secret, new FakeTimeProvider()).RegisterAsync(WebhookUrl, AllowedUpdates, stopHost.Token);

        Assert.That(client.Requests, Has.Exactly(1).InstanceOf<SetWebhookRequest>());
        var request = (SetWebhookRequest)client.Requests[0];
        Assert.Multiple(() =>
        {
            Assert.That(request.Url, Is.EqualTo(WebhookUrl.AbsoluteUri));
            Assert.That(request.MaxConnections, Is.EqualTo(1));
            Assert.That(request.AllowedUpdates, Is.EqualTo(AllowedUpdates));
            Assert.That(request.SecretToken, Is.EqualTo(secret.Value));
        });
    }

    /// <summary>
    /// The registration runs inside a BackgroundService, where an escaping exception stops the
    /// host: a start during a Bot API outage would turn into a restart loop of the container.
    /// </summary>
    [TestCaseSource(nameof(BotApiOutageFailures))]
    public async Task RegisterAsync_WhenTheBotApiFails_RetriesAfterAPauseInsteadOfThrowing(RequestException failure)
    {
        using var stopHost = new CancellationTokenSource();
        var timeProvider = new FakeTimeProvider();
        var client = new ScriptedTelegramBotClient(stopHost);
        client.SetWebhookScript.Enqueue(() => throw failure);

        var registering = CreateRegistrar(client, new TelegramWebhookSecret(), timeProvider).RegisterAsync(WebhookUrl, AllowedUpdates, stopHost.Token);
        timeProvider.Advance(TelegramRetryDelay.Default - TimeSpan.FromSeconds(1));
        var requestsDuringPause = client.Requests.Count;
        var finishedDuringPause = registering.IsCompleted;
        timeProvider.Advance(TimeSpan.FromSeconds(1));

        await registering.WaitAsync(RegistrationTimeout);
        Assert.Multiple(() =>
        {
            Assert.That(requestsDuringPause, Is.EqualTo(1));
            Assert.That(finishedDuringPause, Is.False);
            Assert.That(client.Requests, Has.Exactly(2).InstanceOf<SetWebhookRequest>());
        });
    }

    [Test]
    public async Task RegisterAsync_WhenFloodControlAsksForALongerPause_WaitsThatLong()
    {
        using var stopHost = new CancellationTokenSource();
        var timeProvider = new FakeTimeProvider();
        var client = new ScriptedTelegramBotClient(stopHost);
        client.SetWebhookScript.Enqueue(
            () => throw new ApiRequestException("Too Many Requests", 429, new ResponseParameters { RetryAfter = 30, }));

        var registering = CreateRegistrar(client, new TelegramWebhookSecret(), timeProvider).RegisterAsync(WebhookUrl, AllowedUpdates, stopHost.Token);
        timeProvider.Advance(TimeSpan.FromSeconds(29));
        var requestsDuringPause = client.Requests.Count;
        timeProvider.Advance(TimeSpan.FromSeconds(1));

        await registering.WaitAsync(RegistrationTimeout);
        Assert.Multiple(() =>
        {
            Assert.That(requestsDuringPause, Is.EqualTo(1));
            Assert.That(client.Requests, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void RegisterAsync_WhenStoppedDuringThePause_IsCancelled()
    {
        using var stopHost = new CancellationTokenSource();
        var client = new ScriptedTelegramBotClient(stopHost);
        client.SetWebhookScript.Enqueue(() => throw new RequestException("Bot API Service Failure"));

        var registering = CreateRegistrar(client, new TelegramWebhookSecret(), new FakeTimeProvider()).RegisterAsync(WebhookUrl, AllowedUpdates, stopHost.Token);
        stopHost.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => registering.WaitAsync(RegistrationTimeout));
        Assert.That(client.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void RegisterAsync_WhenTheCallFailsBecauseOfTheStop_ReportsACancellationRatherThanAFailure()
    {
        using var stopHost = new CancellationTokenSource();
        var client = new ScriptedTelegramBotClient(stopHost);
        var failure = new RequestException("Bot API Service Failure");
        client.SetWebhookScript.Enqueue(() =>
        {
            stopHost.Cancel();
            throw failure;
        });

        var cancellation = Assert.CatchAsync<OperationCanceledException>(
            () => CreateRegistrar(client, new TelegramWebhookSecret(), new FakeTimeProvider()).RegisterAsync(WebhookUrl, AllowedUpdates, stopHost.Token));

        Assert.Multiple(() =>
        {
            Assert.That(cancellation.InnerException, Is.SameAs(failure));
            Assert.That(client.Requests, Has.Count.EqualTo(1));
        });
    }

    private static TelegramWebhookRegistrar CreateRegistrar(
        ScriptedTelegramBotClient client,
        TelegramWebhookSecret secret,
        FakeTimeProvider timeProvider)
        => new(NullLogger<TelegramWebhookRegistrar>.Instance, client, secret, timeProvider);
}
