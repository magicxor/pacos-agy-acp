using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types.Enums;

namespace Pacos.Services;

/// <summary>
/// Registers the webhook with Telegram. The secret token is new on every run, so every start
/// registers again - and a start during a Bot API outage has to wait the outage out: an exception
/// escaping to the hosting <see cref="BackgroundService"/> would stop the host.
/// </summary>
public sealed class TelegramWebhookRegistrar
{
    private readonly ILogger<TelegramWebhookRegistrar> _logger;
    private readonly ITelegramBotClient _botClient;
    private readonly TelegramWebhookSecret _webhookSecret;
    private readonly TimeProvider _timeProvider;

    public TelegramWebhookRegistrar(
        ILogger<TelegramWebhookRegistrar> logger,
        ITelegramBotClient botClient,
        TelegramWebhookSecret webhookSecret,
        TimeProvider timeProvider)
    {
        _logger = logger;
        _botClient = botClient;
        _webhookSecret = webhookSecret;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Returns once Telegram has accepted the webhook. A failed call is logged and retried after a
    /// pause, until <paramref name="cancellationToken"/> is cancelled (then throws
    /// <see cref="OperationCanceledException"/>).
    /// </summary>
    public async Task RegisterAsync(
        Uri webhookUrl,
        IEnumerable<UpdateType> allowedUpdates,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                // A single connection makes Telegram deliver updates one by one and in order, as long polling does.
                await _botClient.SetWebhook(
                    webhookUrl.AbsoluteUri,
                    maxConnections: 1,
                    allowedUpdates: allowedUpdates,
                    secretToken: _webhookSecret.Value,
                    cancellationToken: cancellationToken);
                return;
            }
            catch (RequestException e) when (cancellationToken.IsCancellationRequested)
            {
                // Telegram.Bot wraps some cancellations of an in-flight request (e.g. Polly's) as a failure.
                throw new OperationCanceledException("Telegram webhook registration was cancelled.", e, cancellationToken);
            }
            catch (RequestException e)
            {
                var retryDelay = TelegramRetryDelay.After(e);
                _logger.LogError(e, "Failed to register the Telegram webhook {WebhookUrl}, retrying in {RetryDelay}", webhookUrl, retryDelay);
                await Task.Delay(retryDelay, _timeProvider, cancellationToken);
            }
        }
    }
}
