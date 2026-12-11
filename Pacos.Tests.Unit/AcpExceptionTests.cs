using System.Text.Json;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
internal sealed class AcpExceptionTests
{
    [TestCase("agy turn failed: Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 40h47m29s.")]
    [TestCase("agy turn failed: RESOURCE_EXHAUSTED (code 429): Resource has been exhausted (e.g. check quota).")]
    [TestCase("agy error -32603: model unreachable: RESOURCE_EXHAUSTED (code 429)")]
    [TestCase("agy turn failed: request failed (code 429)")]
    public void IsQuotaError_ReturnsTrue_ForQuotaErrors(string message)
    {
        var exception = new AcpException(message);

        Assert.That(exception.IsQuotaError, Is.True);
    }

    [TestCase("agy turn failed: model unreachable")]
    [TestCase("agy error -32602: Unknown model ID: no-such-model")]
    [TestCase("agy process exited")]
    [TestCase("session/new did not return a sessionId")]
    public void IsQuotaError_ReturnsFalse_ForOtherErrors(string message)
    {
        var exception = new AcpException(message);

        Assert.That(exception.IsQuotaError, Is.False);
    }

    [Test]
    public void FromJsonRpcError_KeepsTheCodeAndTheMessage()
    {
        var exception = FromJsonRpcError("""{"code":-32002,"message":"Session not found: 00000000-0000-0000-0000-000000000000"}""");

        Assert.Multiple(() =>
        {
            Assert.That(exception.Code, Is.EqualTo(-32002));
            Assert.That(exception.Message, Is.EqualTo("agy error -32002: Session not found: 00000000-0000-0000-0000-000000000000"));
            Assert.That(exception.IsInvalidParams, Is.False);
            Assert.That(exception.IsAuthenticationRequired, Is.False);
        });
    }

    [TestCase("""{"code":-32603,"message":"Internal error","data":"RESOURCE_EXHAUSTED (code 429)"}""", "agy error -32603: Internal error (RESOURCE_EXHAUSTED (code 429))")]
    [TestCase("""{"code":-32603,"message":"Internal error","data":{"reason":"quota"}}""", """agy error -32603: Internal error ({"reason":"quota"})""")]
    [TestCase("""{"code":-32603,"message":"Internal error","data":null}""", "agy error -32603: Internal error")]
    [TestCase("""{"message":"no code"}""", "agy error 0: no code")]
    [TestCase("{}", "agy error 0: unknown error")]
    public void FromJsonRpcError_AppendsTheErrorData(string error, string expectedMessage)
    {
        Assert.That(FromJsonRpcError(error).Message, Is.EqualTo(expectedMessage));
    }

    [Test]
    public void FromJsonRpcError_RecognizesAQuotaErrorCarriedInTheData()
    {
        var exception = FromJsonRpcError("""{"code":-32603,"message":"Internal error","data":"RESOURCE_EXHAUSTED (code 429)"}""");

        Assert.That(exception.IsQuotaError, Is.True);
    }

    [Test]
    public void IsAuthenticationRequired_ReturnsTrue_ForTheDocumentedError()
    {
        var exception = FromJsonRpcError("""{"code":-32000,"message":"Authentication required"}""");

        Assert.That(exception.IsAuthenticationRequired, Is.True);
    }

    [TestCase("""{"code":-32000,"message":"Something else went wrong"}""")]
    [TestCase("""{"code":-32603,"message":"Authentication required"}""")]
    public void IsAuthenticationRequired_ReturnsFalse_ForOtherErrors(string error)
    {
        Assert.That(FromJsonRpcError(error).IsAuthenticationRequired, Is.False);
    }

    [Test]
    public void IsInvalidParams_ReturnsTrue_ForAnUnknownModel()
    {
        var exception = FromJsonRpcError("""{"code":-32602,"message":"Unknown model ID: no-such-model"}""");

        Assert.That(exception.IsInvalidParams, Is.True);
    }

    private static AcpException FromJsonRpcError(string error)
    {
        using var document = JsonDocument.Parse(error);
        return AcpException.FromJsonRpcError(document.RootElement);
    }
}
