using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Pacos.Tests.Unit;

/// <summary>
/// MCP servers for the live tests, served over Streamable HTTP from the test process: one per
/// path segment, each with the tools it was given. Just enough of the protocol for agy to
/// list the tools and call them.
/// </summary>
internal sealed class LocalMcpServer : IAsyncDisposable
{
    private const string DefaultProtocolVersion = "2025-03-26";
    private const int MethodNotFoundCode = -32601;

    private readonly WebApplication _app;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<LocalMcpTool>> _servers;

    private LocalMcpServer(WebApplication app, IReadOnlyDictionary<string, IReadOnlyList<LocalMcpTool>> servers)
    {
        _app = app;
        _servers = servers;
    }

    /// <summary>
    /// The tool calls received so far, as <c>server/tool</c>.
    /// </summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    public static async Task<LocalMcpServer> StartAsync(IReadOnlyDictionary<string, IReadOnlyList<LocalMcpTool>> servers)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var app = builder.Build();
        var server = new LocalMcpServer(app, servers);

        app.MapPost("/{serverName}", server.HandleAsync);

        // agy also asks for a server-to-client event stream, which these servers have no use for.
        app.MapGet("/{serverName}", static () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));

        await app.StartAsync();
        return server;
    }

    public string UrlOf(string serverName) => $"{_app.Urls.Single()}/{serverName}";

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private async Task<IResult> HandleAsync(string serverName, HttpContext context)
    {
        using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
        var message = document.RootElement;

        if (!message.TryGetProperty("id", out var id))
        {
            return Results.Accepted();
        }

        var tools = _servers.GetValueOrDefault(serverName) ?? [];
        var parameters = message.TryGetProperty("params", out var value) ? value : default;

        object? result = message.GetProperty("method").GetString() switch
        {
            "initialize" => new
            {
                protocolVersion = ReadString(parameters, "protocolVersion") ?? DefaultProtocolVersion,
                capabilities = new { tools = new { } },
                serverInfo = new { name = serverName, version = "1.0.0" },
            },
            "tools/list" => new
            {
                tools = tools.Select(static tool => new
                {
                    name = tool.Name,
                    description = tool.Description,
                    inputSchema = JsonSerializer.Deserialize<JsonElement>(tool.InputSchemaJson),
                }),
            },
            "tools/call" => Call(serverName, tools, parameters),
            "ping" => new { },
            _ => null,
        };

        return result is null
            ? Results.Json(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = MethodNotFoundCode, message = "method not found" } })
            : Results.Json(new { jsonrpc = "2.0", id = id.Clone(), result });
    }

    private object Call(string serverName, IReadOnlyList<LocalMcpTool> tools, JsonElement parameters)
    {
        var toolName = ReadString(parameters, "name");
        Calls.Enqueue($"{serverName}/{toolName}");

        if (tools.FirstOrDefault(tool => tool.Name == toolName) is not { } tool)
        {
            return ToolResult($"unknown tool: {toolName}", isError: true);
        }

        try
        {
            var arguments = parameters.TryGetProperty("arguments", out var value) ? value : default;
            return ToolResult(tool.Handler(arguments), isError: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
        {
            return ToolResult($"{toolName} failed: {e.Message}", isError: true);
        }
    }

    private static object ToolResult(string text, bool isError)
        => new { content = new[] { new { type = "text", text } }, isError };

    private static string? ReadString(JsonElement element, string propertyName)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(propertyName, out var value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}
