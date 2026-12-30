using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Pacos.Models;
using Pacos.Services.Acp;
using Pacos.Services.ImageConversion;

namespace Pacos.Services.GenerativeAi;

/// <summary>
/// Application-level facade over the agy session pool. It builds the textual
/// prompt (persona lives in a per-chat steering file, tool instructions in per-chat
/// agent skills — see <see cref="ChatWorkspaceProvisioner"/>), shuttles attached files
/// through the chat's scratch directories, and returns the agent's reply together
/// with any files it produced.
/// </summary>
public sealed class ChatService : IAsyncDisposable
{
    private readonly ILogger<ChatService> _logger;
    private readonly AcpSessionPool _sessionPool;
    private readonly ChatWorkspaceProvisioner _workspaceProvisioner;
    private readonly InputImageNormalizer _inputImageNormalizer;
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _chatSemaphores = new();

    public ChatService(
        ILogger<ChatService> logger,
        AcpSessionPool sessionPool,
        ChatWorkspaceProvisioner workspaceProvisioner,
        InputImageNormalizer inputImageNormalizer)
    {
        _logger = logger;
        _sessionPool = sessionPool;
        _workspaceProvisioner = workspaceProvisioner;
        _inputImageNormalizer = inputImageNormalizer;
    }

    public async Task<ChatResponseInfo> GetResponseAsync(
        long chatId,
        bool isGroupChat,
        long messageId,
        string authorName,
        string messageText,
        IReadOnlyList<ChatInputFile>? attachments = null)
    {
        var chatSemaphore = GetOrCreateChatSemaphore(chatId);
        await chatSemaphore.WaitAsync();

        try
        {
            var workingDir = EnsureChatWorkspace(chatId, isGroupChat);

            using var workspace = TempWorkspace.Create(workingDir);
            if (workspace.StaleOutputFiles.Count > 0)
            {
                _logger.LogWarning(
                    "Could not remove {Count} file(s) an earlier turn left in {Path}; they will not be delivered",
                    workspace.StaleOutputFiles.Count,
                    workspace.OutputDirectory);
            }

            var inputFiles = new List<(string Path, ChatInputOrigin Origin)>();
            if (attachments is not null)
            {
                var normalizedAttachments = attachments.Select(_inputImageNormalizer.Normalize).ToList();
                var fileNames = ResolveFileNames(normalizedAttachments, messageId);

                foreach (var (attachment, fileName) in normalizedAttachments.Zip(fileNames))
                {
                    var inputFilePath = workspace.WriteInputFile(attachment.Bytes, fileName);
                    inputFiles.Add((inputFilePath, attachment.Origin));
                    _logger.LogInformation("Stored attached file ({Origin}) for chat {ChatId} at {Path}", attachment.Origin, chatId, inputFilePath);
                }
            }

            var prompt = BuildPrompt(messageText, inputFiles, workspace.OutputDirectory, workspace.TempDirectory);
            _logger.LogInformation("Prompting the agent for chat {ChatId} with: {Prompt}", chatId, prompt);

            var result = await _sessionPool.PromptAsync(chatId, prompt, workspace.HasOutputFiles, CancellationToken.None);

            var outputFiles = workspace.CollectOutputFiles();
            if (outputFiles.Count > 0)
            {
                _logger.LogInformation("Agent produced {Count} output file(s) for chat {ChatId}", outputFiles.Count, chatId);
            }

            return ToChatResponse(result, outputFiles);
        }
        finally
        {
            chatSemaphore.Release();
        }
    }

    /// <summary>
    /// Combines a turn's text with the output files collected after it. A timed-out turn is
    /// only a failure when it produced nothing usable: partial text or files written before
    /// the deadline are still delivered, flagged as <see cref="ChatResponseInfo.TimedOut"/> so
    /// the reply can say it is incomplete. Throwing (instead of returning the empty reply)
    /// keeps the retry policy from rerunning a turn that already exhausted its budget.
    /// <para>
    /// The same goes for a turn that ended on a refused permission request and stayed silent
    /// through its continuations: rerun, it would only get the same actions refused again.
    /// </para>
    /// </summary>
    internal static ChatResponseInfo ToChatResponse(AcpPromptResult result, IReadOnlyList<OutputFile> outputFiles)
    {
        var responseText = result.Text.Trim();
        var hasNothingUsable = responseText.Length == 0 && outputFiles.Count == 0;

        if (result.TimedOut && hasNothingUsable)
        {
            throw new AgyTurnTimeoutException("agy turn hit its time budget without producing a reply");
        }

        if (result.EndedOnRefusal && hasNothingUsable)
        {
            throw new AgyTurnRefusedException("the security policy refused what the agent tried to do, and it gave no reply");
        }

        return new ChatResponseInfo(responseText, outputFiles, result.TimedOut, ContextReset: result.ContextPoisoned);
    }

    public async Task ResetChatHistoryAsync(long chatId)
    {
        var chatSemaphore = GetOrCreateChatSemaphore(chatId);
        await chatSemaphore.WaitAsync();

        try
        {
            await _sessionPool.ResetAsync(chatId);
            _logger.LogInformation("Chat history for chat ID {ChatId} has been reset", chatId);
        }
        finally
        {
            chatSemaphore.Release();
        }
    }

    private static string BuildPrompt(string messageText, IReadOnlyList<(string Path, ChatInputOrigin Origin)> inputFiles, string outputDirectory, string tempDirectory)
    {
        var builder = new StringBuilder();

        foreach (var (path, origin) in inputFiles)
        {
            var label = origin switch
            {
                ChatInputOrigin.RepliedMessage => "Файл из сообщения, на которое отвечает пользователь",
                _ => "Файл из сообщения пользователя",
            };
            builder.Append("[SYSTEM: ").Append(label).Append(": ").Append(path).AppendLine("]");
        }

        // Detailed file-delivery rules live in the steering file (AGENTS.md); here
        // we only point at the output and temp directories.
        builder
            .Append("[SYSTEM: Выходная директория для файлов: ")
            .Append(outputDirectory)
            .AppendLine("]")
            .Append("[SYSTEM: Временная директория (не отправляется пользователю): ")
            .Append(tempDirectory)
            .AppendLine("]")
            .AppendLine();

        builder.Append(messageText);

        return builder.ToString();
    }

    private string EnsureChatWorkspace(long chatId, bool isGroupChat)
    {
        var workingDir = _sessionPool.GetWorkingDirectory(chatId);
        _workspaceProvisioner.Provision(workingDir, isGroupChat);

        return workingDir;
    }

    /// <summary>
    /// Names the input files of a turn. The only file of a message keeps the plain
    /// <c>{origin}_{messageId}</c> name; several files of one message would collide under it,
    /// so they are numbered in reading order.
    /// </summary>
    internal static IReadOnlyList<string> ResolveFileNames(IReadOnlyList<ChatInputFile> attachments, long messageId)
    {
        var fileCountsByOrigin = attachments.CountBy(attachment => attachment.Origin).ToDictionary();
        var ordinalsByOrigin = new Dictionary<ChatInputOrigin, int>();
        var fileNames = new List<string>(attachments.Count);

        foreach (var attachment in attachments)
        {
            var origin = attachment.Origin;
            var ordinal = ordinalsByOrigin.GetValueOrDefault(origin) + 1;
            ordinalsByOrigin[origin] = ordinal;

            var prefix = origin switch
            {
                ChatInputOrigin.RepliedMessage => "replied_message",
                _ => "user_message",
            };
            var ordinalSuffix = fileCountsByOrigin[origin] > 1
                ? string.Create(CultureInfo.InvariantCulture, $"_{ordinal}")
                : string.Empty;
            var extension = MimeToExtension(attachment.MimeType);

            fileNames.Add(string.Create(CultureInfo.InvariantCulture, $"{prefix}_{messageId}{ordinalSuffix}{extension}"));
        }

        return fileNames;
    }

    private static string MimeToExtension(string? mimeType) => mimeType?.ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        "image/gif" => ".gif",
        "video/mp4" => ".mp4",
        "video/webm" => ".webm",
        "audio/mpeg" => ".mp3",
        "audio/ogg" => ".ogg",
        "application/pdf" => ".pdf",
        _ => ".bin",
    };

    private SemaphoreSlim GetOrCreateChatSemaphore(long chatId)
    {
        return _chatSemaphores.GetOrAdd(chatId, _ => new SemaphoreSlim(initialCount: 1, maxCount: 1));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var semaphore in _chatSemaphores.Values)
        {
            semaphore.Dispose();
        }

        _chatSemaphores.Clear();

        await _sessionPool.DisposeAsync();
    }
}
