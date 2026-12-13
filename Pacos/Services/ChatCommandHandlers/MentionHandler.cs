using NTextCat;
using Pacos.Constants;
using Pacos.Extensions;
using Pacos.Models;
using Pacos.Services.Acp;
using Pacos.Services.GenerativeAi;
using Pacos.Services.Markdown;
using Pacos.Services.VideoConversion;
using Polly;
using Polly.Contrib.WaitAndRetry;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Pacos.Services.ChatCommandHandlers;

public sealed class MentionHandler
{
    private const string UnknownRepliedToAuthor = "Original Poster";

    private readonly ILogger<MentionHandler> _logger;
    private readonly RankedLanguageIdentifier _rankedLanguageIdentifier;
    private readonly ChatService _chatService;
    private readonly MarkdownConversionService _markdownConversionService;
    private readonly VideoConverter _videoConverter;
    private readonly TelegramMediaService _telegramMediaService;
    private readonly OutputFileSender _outputFileSender;

    public MentionHandler(
        ILogger<MentionHandler> logger,
        RankedLanguageIdentifier rankedLanguageIdentifier,
        ChatService chatService,
        MarkdownConversionService markdownConversionService,
        VideoConverter videoConverter,
        TelegramMediaService telegramMediaService,
        OutputFileSender outputFileSender)
    {
        _logger = logger;
        _rankedLanguageIdentifier = rankedLanguageIdentifier;
        _chatService = chatService;
        _markdownConversionService = markdownConversionService;
        _videoConverter = videoConverter;
        _telegramMediaService = telegramMediaService;
        _outputFileSender = outputFileSender;
    }

    /// <summary>
    /// Produces a human-readable description of where a message originally came from, or
    /// <c>null</c> if there is no origin (or the origin type is unsupported).
    /// </summary>
    private static string? DescribeMessageOrigin(MessageOrigin? origin) => origin switch
    {
        MessageOriginUser user => DescribeUser(user.SenderUser),
        MessageOriginHiddenUser hiddenUser => string.IsNullOrWhiteSpace(hiddenUser.SenderUserName)
            ? "a hidden user"
            : $"user {hiddenUser.SenderUserName}",
        MessageOriginChannel channel => string.IsNullOrWhiteSpace(channel.AuthorSignature)
            ? $"channel \"{channel.Chat.Title}\""
            : $"channel \"{channel.Chat.Title}\" ({channel.AuthorSignature})",
        MessageOriginChat chat => string.IsNullOrWhiteSpace(chat.AuthorSignature)
            ? $"group \"{chat.SenderChat.Title}\""
            : $"group \"{chat.SenderChat.Title}\" ({chat.AuthorSignature})",
        _ => null,
    };

    private static string DescribeUser(User user)
    {
        var name = user.Username ?? string.Join(' ', user.FirstName, user.LastName).Trim();
        return string.IsNullOrWhiteSpace(name) ? "an unknown user" : $"user {name}";
    }

    private async Task<ChatResponseInfo> GetChatResponseWithRetryAsync(
        long chatId,
        bool isGroupChat,
        long messageId,
        string authorName,
        string messageText,
        IReadOnlyList<ChatInputFile> attachments)
    {
        // Exponential backoff with jitter instead of a near-instant retry: during an
        // upstream quota storm (HTTP 429) every failed turn tears down the agy
        // session, so an immediate retry spawns a fresh process whose own burst of
        // startup API calls only amplifies the throttling.
        var sleepDurations = Backoff.DecorrelatedJitterBackoffV2(
            medianFirstRetryDelay: TimeSpan.FromSeconds(5),
            retryCount: 3);

        var retryPolicy = BuildChatResponseRetryPolicy(
            sleepDurations,
            (outcome, delay, retryNumber) => _logger.LogWarning(
                outcome.Exception,
                "Chat response attempt {RetryNumber} failed for chat {ChatId}; retrying in {Delay}",
                retryNumber,
                chatId,
                delay));

        return await retryPolicy.ExecuteAsync(() => _chatService.GetResponseAsync(
            chatId,
            isGroupChat,
            messageId,
            authorName,
            messageText,
            attachments
        ));
    }

    /// <summary>
    /// Builds the chat-response retry policy. Transient ACP/IO failures, session-setup
    /// handshake timeouts and empty results — which fail fast and may succeed on a fresh
    /// session — are retried, but <see cref="AgyTurnTimeoutException"/> is deliberately not
    /// handled: an over-budget turn would redo the same work and exhaust the budget again, so
    /// it must run exactly once. Neither is <see cref="AgyTurnRefusedException"/>: the actions
    /// the policy refused would be refused again. Taking the sleep durations as a parameter keeps the policy
    /// fast to exercise in tests.
    /// </summary>
    internal static IAsyncPolicy<ChatResponseInfo> BuildChatResponseRetryPolicy(
        IEnumerable<TimeSpan> sleepDurations,
        Action<DelegateResult<ChatResponseInfo>, TimeSpan, int> onRetry)
    {
        return Policy
            .Handle<AcpException>()
            .Or<TimeoutException>()
            .Or<HttpRequestException>()
            .Or<IOException>()
            .OrResult<ChatResponseInfo>(x => string.IsNullOrWhiteSpace(x.Text) && x.Files.Count == 0)
            .WaitAndRetryAsync(
                sleepDurations,
                (outcome, delay, retryNumber, _) => onRetry(outcome, delay, retryNumber));
    }

    private static string? PollToText(Poll? poll)
    {
        if (poll is null)
        {
            return null;
        }

        var optionsText = string.Join(", ", poll.Options.Select((o, i) => $"{i + 1}) {o.Text}"));
        return $"Poll: {poll.Question} | Description: {poll.Description} | Options: {optionsText}";
    }

    private static string? RichMessageToText(RichMessage? richMessage)
    {
        return richMessage?.GetPlainText();
    }

    /// <summary>
    /// Resolves the replied-to content the agent should see. When the reply quotes only a part of
    /// the original message, that fragment is what the user asks about, so it replaces the full
    /// text of the original message.
    /// </summary>
    internal static (string Text, bool IsQuotedFragment) ResolveRepliedToText(Message updateMessage)
    {
        var quotedFragment = updateMessage.GetQuotedFragment();
        if (quotedFragment is not null)
        {
            return (quotedFragment, true);
        }

        var repliedToMessage = updateMessage.ReplyToMessage;
        var repliedToText = (repliedToMessage?.Text
                             ?? repliedToMessage?.Caption
                             ?? PollToText(repliedToMessage?.Poll)
                             ?? RichMessageToText(repliedToMessage?.RichMessage)
                             ?? string.Empty)
            .Trim();

        return (repliedToText, false);
    }

    /// <summary>
    /// Resolves who wrote the replied-to message and, when that message is itself a forward, the
    /// source it was forwarded from. A reply to a message of another chat carries no author field:
    /// everything known about it arrives in <see cref="Message.ExternalReply"/>, whose origin
    /// already names the author.
    /// </summary>
    internal static (string Author, string? ForwardSource) ResolveRepliedToAuthor(Message updateMessage)
    {
        if (updateMessage.ReplyToMessage is { } repliedToMessage)
        {
            var from = repliedToMessage.From;
            var author = from?.Username ?? string.Join(' ', from?.FirstName, from?.LastName).Trim();

            return (
                string.IsNullOrWhiteSpace(author) ? UnknownRepliedToAuthor : author,
                DescribeMessageOrigin(repliedToMessage.ForwardOrigin));
        }

        return (DescribeMessageOrigin(updateMessage.ExternalReply?.Origin) ?? UnknownRepliedToAuthor, null);
    }

    internal static string BuildRepliedToHeader(string repliedToAuthor, string? forwardSource, bool isQuotedFragment)
    {
        var subject = isQuotedFragment
            ? $"Quoted Part of the Message by {repliedToAuthor}"
            : $"Original Message by {repliedToAuthor}";

        return forwardSource != null
            ? $"--- {subject} (forwarded from {forwardSource}): ---"
            : $"--- {subject}: ---";
    }

    public async Task HandleMentionAsync(
        ITelegramBotClient botClient,
        Message updateMessage,
        string messageText,
        bool isGroupChat,
        string author,
        string currentMention,
        CancellationToken cancellationToken)
    {
        // Remove the mention from the message
        messageText = messageText.Substring(currentMention.Length).TrimStart(',', ' ', '.', '!', '?', ':', ';').Trim();

        // Check for replied-to message text (only the quoted part when the user quoted one)
        var (repliedToMessageText, isQuotedFragment) = ResolveRepliedToText(updateMessage);

        // Only exit early if both message and replied-to message are empty
        if (string.IsNullOrEmpty(messageText) && string.IsNullOrEmpty(repliedToMessageText))
        {
            return;
        }

        var language = _rankedLanguageIdentifier.Identify(messageText).FirstOrDefault();
        var languageCode = language?.Item1?.Iso639_3 ?? "eng";

        // Determine the full message to send to the LLM, including replied-to message if present
        string fullMessageToLlm;
        string originalMessageLogInfo = string.Empty;

        // repliedToMessageText was already computed above (incl. quote/Poll/RichMessage fallbacks) — reuse it here.
        // A quote can also arrive without ReplyToMessage, e.g. when replying to a message of another chat.
        if (!string.IsNullOrEmpty(repliedToMessageText))
        {
            // If the replied-to message is itself a forward, surface its original source to the LLM
            var (repliedToAuthor, forwardSource) = ResolveRepliedToAuthor(updateMessage);
            var originalMessageHeader = BuildRepliedToHeader(repliedToAuthor, forwardSource, isQuotedFragment);

            fullMessageToLlm = $"{author} (replying to {repliedToAuthor}): {messageText}\n\n{originalMessageHeader}\n{repliedToMessageText}";

            var logSubject = isQuotedFragment ? "Quoted part by" : "Original by";
            originalMessageLogInfo = forwardSource != null
                ? $" | {logSubject} {repliedToAuthor} (forwarded from {forwardSource}): \"{repliedToMessageText.Cut(50)}\"" // Cut for brevity in logs
                : $" | {logSubject} {repliedToAuthor}: \"{repliedToMessageText.Cut(50)}\""; // Cut for brevity in logs
        }
        else
        {
            fullMessageToLlm = $"{author}: {messageText}"; // Not a reply, or the replied-to message has no text/caption
        }

        _logger.LogInformation("Processing prompt from {Author} (lang={LanguageCode}): \"{UserMessage}\"{OriginalMessageLog}",
            author,
            languageCode,
            messageText,
            originalMessageLogInfo);

        const int maxFileSize = 10_000_000;

        // Collect media from both the user's own message and the post it replies to, so the
        // agent receives all of their files. The order (user first, then replied-to) matches reading order.
        var attachments = new List<ChatInputFile>();
        await AddAttachmentsAsync(updateMessage, ChatInputOrigin.UserMessage);
        await AddAttachmentsAsync(updateMessage.ReplyToMessage, ChatInputOrigin.RepliedMessage);

        ChatResponseInfo response;

        try
        {
            response = await GetChatResponseWithRetryAsync(
                updateMessage.Chat.Id,
                isGroupChat,
                updateMessage.Id,
                author,
                fullMessageToLlm,
                attachments
            );
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to get chat response for {Author}", author);
            response = new ChatResponseInfo($"{e.GetType().Name}: {e.Message}", []);
        }

        // Short replies keep the classic MarkdownV2 message. A rich message, which allows up to
        // MaxTelegramRichMessageLength, is used for anything longer than the regular message limit
        // and for replies with tables or formulas, which only a rich message can display
        var replyText = response.ToReplyText(Const.MaxTelegramRichMessageLength);

        if (string.IsNullOrWhiteSpace(replyText) && response.Files.Count == 0)
        {
            replyText = "Error: Received empty response from chat service.";
        }

        if (!string.IsNullOrWhiteSpace(replyText))
        {
            var richMarkdownDocument = _markdownConversionService.ParseRichMarkdown(replyText);

            if (replyText.Length > Const.MaxTelegramMessageLength)
            {
                // The fallback is cut to the regular message limit, so a partial reply keeps
                // its timeout notice even when rich delivery fails
                await SendRichReply(
                    richMarkdownDocument,
                    () => SendReply(response.ToReplyText(Const.MaxTelegramMessageLength), ParseMode.None));
            }
            else if (richMarkdownDocument.RequiresRichMessage)
            {
                await SendRichReply(richMarkdownDocument, SendMarkdownReply);
            }
            else
            {
                await SendMarkdownReply();
            }
        }

        // The text reply is already sent above as a separate message, so the
        // output files carry no caption here.
        await _outputFileSender.SendAsync(
            botClient,
            updateMessage.Chat.Id,
            updateMessage.MessageId,
            response.Files,
            caption: null,
            cancellationToken);

        return;

        async Task AddAttachmentsAsync(Message? sourceMessage, ChatInputOrigin origin)
        {
            var allFileMetadata = TelegramMediaService.GetAllFileMetadata(sourceMessage);

            foreach (var fileMetadata in allFileMetadata.Take(Const.MaxInputFilesPerMessage))
            {
                var attachment = await DownloadAttachmentAsync(fileMetadata, origin);
                if (attachment is not null)
                {
                    attachments.Add(attachment);
                }
            }

            var skippedFileCount = allFileMetadata.Count - Const.MaxInputFilesPerMessage;
            if (skippedFileCount <= 0)
            {
                return;
            }

            _logger.LogWarning("Skipped {SkippedFileCount} file(s) ({Origin}) over the limit of {MaxFileCount} for message from {Author}",
                skippedFileCount,
                origin,
                Const.MaxInputFilesPerMessage,
                author);

            // Surface the skipped files to the LLM, so it does not answer as if it has seen them all.
            fullMessageToLlm = $"{fullMessageToLlm}\n\n[Media limit: {skippedFileCount} more file(s) from the message were not attached]";
        }

        async Task<ChatInputFile?> DownloadAttachmentAsync(TelegramFileMetadata fileMetadata, ChatInputOrigin origin)
        {
            _logger.LogInformation("Media info ({Origin}) for message from {Author}: FileId={FileId}, MimeType={MimeType}",
                origin,
                author,
                fileMetadata.FileId,
                fileMetadata.MimeType);

            var media = await _telegramMediaService.DownloadMediaAsync(fileMetadata, botClient, cancellationToken);
            var mimeType = fileMetadata.MimeType;

            if (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) && media.FileBytes is not null)
            {
                try
                {
                    var originalBytes = media.FileBytes;
                    media.FileBytes = await _videoConverter.ConvertAsync(originalBytes, maxFileSize, cancellationToken);

                    // The converter returns the input as-is when it fits, otherwise a transcoded MP4.
                    if (!ReferenceEquals(media.FileBytes, originalBytes))
                    {
                        mimeType = "video/mp4";
                    }
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Failed to convert video for {Author}. Error: {ErrorMessage}", author, e.Message);
                    media.FileBytes = null;
                    media.ErrorMessage = $"Video conversion failed: {e.Message}";
                }
            }

            if (media.FileBytes is null)
            {
                if (media.ErrorMessage is not null)
                {
                    // Surface the download/conversion error to the LLM (see rule 11 in Const.SystemPrompt).
                    fullMessageToLlm = $"{fullMessageToLlm}\n\n[Media download error: {media.ErrorMessage}]";
                }

                return null;
            }

            return new ChatInputFile(media.FileBytes, mimeType, origin);
        }

        async Task SendReply(string text, ParseMode parseMode)
        {
            await botClient.SendMessage(
                new ChatId(updateMessage.Chat.Id),
                text,
                parseMode,
                new ReplyParameters { MessageId = updateMessage.MessageId, },
                cancellationToken: cancellationToken);
        }

        async Task SendMarkdownReply()
        {
            var markdownReplyText = _markdownConversionService.ConvertToTelegramMarkdown(replyText);

            _logger.LogInformation("Replying to {Author} with: {ReplyText}", author, replyText);

            try
            {
                await SendReply(markdownReplyText, ParseMode.MarkdownV2);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to send message with MarkdownV2. Falling back to plain text");
                await SendReply(replyText, ParseMode.None);
            }
        }

        async Task SendRichReply(RichMarkdownDocument document, Func<Task> sendFallbackReply)
        {
            var richMarkdownText = document.ToTelegramRichMarkdown();

            _logger.LogInformation(
                "Replying to {Author} with a rich message of {Length} characters (tables: {HasTables}, formulas: {HasMath})",
                author,
                replyText.Length,
                document.HasTables,
                document.HasMath);

            try
            {
                await botClient.SendRichMessage(
                    new ChatId(updateMessage.Chat.Id),
                    new InputRichMessage { Markdown = richMarkdownText, },
                    new ReplyParameters { MessageId = updateMessage.MessageId, },
                    cancellationToken: cancellationToken);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to send rich message. Falling back to a regular message");
                await sendFallbackReply();
            }
        }
    }
}
