using Telegram.Bot.Exceptions;

namespace Pacos.Services;

/// <summary>
/// The pause between a failed Telegram call and its repeat, for the calls the bot repeats until
/// they succeed: receiving updates and registering the webhook.
/// </summary>
public static class TelegramRetryDelay
{
    internal static readonly TimeSpan Default = TimeSpan.FromSeconds(5);

    // Flood control (429) may ask for a longer pause than the default one.
    public static TimeSpan After(RequestException exception)
        => exception is ApiRequestException { Parameters.RetryAfter: { } retryAfterSeconds }
           && TimeSpan.FromSeconds(retryAfterSeconds) > Default
            ? TimeSpan.FromSeconds(retryAfterSeconds)
            : Default;
}
