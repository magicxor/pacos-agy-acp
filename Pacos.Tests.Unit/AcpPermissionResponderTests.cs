using System.Text.Json;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AcpPermissionResponderTests
{
    [Test]
    public void Reject_SelectsTheOneTimeRejectOption()
    {
        var outcome = Reject("""
            {"options":[
              {"optionId":"allow-always","name":"Always allow","kind":"allow_always"},
              {"optionId":"allow-once","name":"Allow","kind":"allow_once"},
              {"optionId":"reject-always","name":"Always deny","kind":"reject_always"},
              {"optionId":"reject-once","name":"Deny","kind":"reject_once"}
            ]}
            """);

        Assert.That(outcome, Is.EqualTo(new AcpPermissionOutcome("selected", "reject-once")));
    }

    /// <summary>
    /// Selecting an "always" option would make agy write a rule into settings.json, so without
    /// a one-time reject option the request is cancelled rather than answered with one of them.
    /// </summary>
    [TestCase("""{"options":[{"optionId":"allow-once","kind":"allow_once"},{"optionId":"reject-always","kind":"reject_always"}]}""")]
    [TestCase("""{"options":[{"optionId":"allow-always","kind":"allow_always"}]}""")]
    [TestCase("""{"options":[{"kind":"reject_once"}]}""")]
    [TestCase("""{"options":[]}""")]
    [TestCase("""{"options":"reject_once"}""")]
    [TestCase("{}")]
    [TestCase("null")]
    public void Reject_CancelsTheRequest_WithoutAOneTimeRejectOption(string parameters)
    {
        Assert.That(Reject(parameters), Is.EqualTo(new AcpPermissionOutcome("cancelled", OptionId: null)));
    }

    [Test]
    public void Reject_SerializesACancelledOutcomeWithoutAnOptionId()
    {
        var json = JsonSerializer.Serialize(Reject("{}"));

        Assert.That(json, Is.EqualTo("""{"outcome":"cancelled"}"""));
    }

    [TestCase("""{"toolCall":{"title":"rm -rf /","kind":"execute"}}""", "rm -rf / (execute)")]
    [TestCase("""{"toolCall":{"title":"rm -rf /"}}""", "rm -rf /")]
    [TestCase("""{"toolCall":{"kind":"execute"}}""", "execute")]
    [TestCase("{}", "(no description)")]
    public void Describe_NamesTheRequestedToolCall(string parameters, string expected)
    {
        using var document = JsonDocument.Parse(parameters);

        Assert.That(AcpPermissionResponder.Describe(document.RootElement), Is.EqualTo(expected));
    }

    private static AcpPermissionOutcome Reject(string parameters)
    {
        using var document = JsonDocument.Parse(parameters);
        return AcpPermissionResponder.Reject(document.RootElement);
    }
}
