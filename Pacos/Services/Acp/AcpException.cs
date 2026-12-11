using System.Globalization;
using System.Text.Json;

namespace Pacos.Services.Acp;

/// <summary>
/// Raised when agy reports a JSON-RPC error, fails a turn (see <see cref="AgyTurnFailedException"/>),
/// terminates unexpectedly, or otherwise violates the expected protocol flow.
/// </summary>
public class AcpException : Exception
{
    private const long AuthenticationRequiredCode = -32000;
    private const long InvalidParamsCode = -32602;
    private const int MaxErrorDataLength = 500;

    public AcpException(string message)
        : base(message)
    {
    }

    public AcpException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AcpException(string message, long code)
        : base(message)
    {
        Code = code;
    }

    /// <summary>
    /// The JSON-RPC error code, when the failure was a JSON-RPC error response.
    /// </summary>
    public long? Code { get; }

    /// <summary>
    /// True when the reported error looks like an upstream quota/rate-limit
    /// rejection (HTTP 429 / RESOURCE_EXHAUSTED / "Individual quota reached"). Drives the
    /// decision to retry the prompt on a fallback model served from a separate quota pool.
    /// </summary>
    public bool IsQuotaError =>
        Message.Contains("RESOURCE_EXHAUSTED", StringComparison.Ordinal)
        || Message.Contains("code 429", StringComparison.OrdinalIgnoreCase)
        || Message.Contains("quota", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when agy has no usable credentials and expects the client to call
    /// <c>authenticate</c> first.
    /// </summary>
    public bool IsAuthenticationRequired =>
        Code == AuthenticationRequiredCode
        && Message.Contains("Authentication required", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when agy rejected a request parameter, e.g. an unknown model or mode id.
    /// </summary>
    public bool IsInvalidParams => Code == InvalidParamsCode;

    /// <summary>
    /// Builds the exception for the <c>error</c> member of a JSON-RPC response.
    /// </summary>
    public static AcpException FromJsonRpcError(JsonElement error)
    {
        var code = error.TryGetProperty("code", out var codeElement)
                   && codeElement.ValueKind == JsonValueKind.Number
                   && codeElement.TryGetInt64(out var parsedCode)
            ? parsedCode
            : 0;
        var message = error.GetStringOrNull("message") ?? "unknown error";
        var details = DescribeData(error);

        var text = details is null
            ? string.Create(CultureInfo.InvariantCulture, $"agy error {code}: {message}")
            : string.Create(CultureInfo.InvariantCulture, $"agy error {code}: {message} ({details})");

        return new AcpException(text, code);
    }

    private static string? DescribeData(JsonElement error)
    {
        if (!error.TryGetProperty("data", out var data)
            || data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        var text = data.ValueKind == JsonValueKind.String
            ? data.GetString()
            : data.GetRawText();

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return text.Length > MaxErrorDataLength
            ? text[..MaxErrorDataLength]
            : text;
    }
}
