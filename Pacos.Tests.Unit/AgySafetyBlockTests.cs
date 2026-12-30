using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AgySafetyBlockTests
{
    // The error as it reached the chat.
    private const string Error =
        "⚠ agent executor error: generating and executing: A response attempt was blocked by content safety filters: The prompt could not be submitted. The prompt contains sensitive words that violate Google's Generative AI Prohibited Use policy (https://policies.google.com/terms/generative-ai/use-policy). Try rephrasing the prompt. If you think this was an error, send feedback (https://aistudio.google.com/docs/troubleshooting).";

    private const string RetryTrailer = "Output retries exhausted after 4 attempts";

    /// <summary>
    /// How agy splits the error into messages and lines is not known, only how it reads.
    /// </summary>
    [TestCase($"\n{Error}\n{RetryTrailer}\n")]
    [TestCase($"{Error}\n{RetryTrailer}")]
    [TestCase($"\n{Error}\n\n{RetryTrailer}\n")]
    [TestCase($"\n{Error}\n")]
    [TestCase($"\n{Error}\n", $"{RetryTrailer}\n")]
    [TestCase("Половина ответа.", $"\n{Error}\n{RetryTrailer}\n")]
    [TestCase($"Половина ответа.\n{Error}\n{RetryTrailer}\n")]
    public void IsReportedIn_ReturnsTrue_ForTheBlockError(params string[] messages)
    {
        Assert.That(AgySafetyBlock.IsReportedIn(messages), Is.True);
    }

    /// <summary>
    /// The error as the bot logged it, and another wording of it copied from Telegram, where
    /// the warning sign may come with an emoji variation selector.
    /// </summary>
    [TestCase("⚠ agent executor error: generating and executing: A response attempt was blocked by content safety filters: The prompt could not be submitted. The prompt contains sensitive words that violate Google's [Generative AI Prohibited Use policy](https://policies.google.com/terms/generative-ai/use-policy). Try rephrasing the prompt. If you think this was an error, [send feedback](https://aistudio.google.com/docs/troubleshooting).")]
    [TestCase("⚠ agent executor error: generating and executing: A response attempt was blocked by content safety filters: This request was blocked by Gemini's filters. They can occasionally trigger by mistake on safe coding, security, or biology-related queries. Please try rephrasing your prompt. You can send feedback (https://aistudio.google.com/docs/troubleshooting#file-bug) or read more about our policies here (https://policies.google.com/terms/generative-ai/use-policy).")]
    [TestCase("⚠\uFE0F agent executor error: generating and executing: A response attempt was blocked by content safety filters: This request was blocked by Gemini's filters. They can occasionally trigger by mistake on safe coding, security, or biology-related queries. Please try rephrasing your prompt. You can send feedback (https://aistudio.google.com/docs/troubleshooting#file-bug) or read more about our policies here (https://policies.google.com/terms/generative-ai/use-policy).")]
    public void IsReportedIn_ReturnsTrue_ForOtherSamplesOfTheError(string error)
    {
        Assert.That(AgySafetyBlock.IsReportedIn([$"\n{error}\n{RetryTrailer}\n"]), Is.True);
    }

    [TestCase("\n⚠ A response attempt was Blocked By Content Safety Filters.\n")]
    [TestCase("\n⚠ The prompt contains sensitive words.\n")]
    [TestCase("\n⚠ This violates the Generative AI Prohibited Use Policy.\n")]
    [TestCase("\n⚠ See https://policies.google.com/terms/generative-ai/use-policy.\n")]
    public void IsReportedIn_ReturnsTrue_ForAnyFragmentOfTheError(string message)
    {
        Assert.That(AgySafetyBlock.IsReportedIn([message]), Is.True);
    }

    [TestCase("\n⚠ Individual quota reached. Resets in 40h47m29s.\n")]
    [TestCase($"\n⚠ model unreachable\n{RetryTrailer}\n")]
    [TestCase("Запрос был blocked by content safety filters, переформулируй его.")]
    [TestCase($"Ты прислал ошибку `{Error}`: сработал фильтр Google.")]
    [TestCase($"```\n{Error}\n{RetryTrailer}\n```\n\nЭто значит, что сработал фильтр Google.")]
    [TestCase($"{Error}\nЭто значит, что сработал фильтр Google.")]
    [TestCase($"{Error}\n{RetryTrailer}\nЭто значит, что сработал фильтр Google.")]
    [TestCase($"Вот что ответил Google:\n```\n{Error}\n{RetryTrailer}\n```")]
    [TestCase($"Вот что ответил Google:\n\n    {Error}")]
    [TestCase("")]
    public void IsReportedIn_ReturnsFalse_ForAnythingElse(string message)
    {
        Assert.That(AgySafetyBlock.IsReportedIn([message]), Is.False);
    }
}
