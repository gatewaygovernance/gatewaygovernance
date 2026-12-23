using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpServer.Sdk.Audit;
using McpServer.Sdk.Authorization;
using McpServer.Sdk.Errors;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Identity;
using McpServer.Sdk.Telemetry;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace McpServer.Sdk.Pipeline;

/// <summary>
/// Runs in front of the MCP endpoint, before any connector code. It runs after routing and guards every endpoint that
/// carries <see cref="GuardedMcpEndpoint"/>, so a case or trailing-slash variant of the path that routing still matches
/// is guarded too. Every request is authenticated (MS-01, MS-02), and a
/// <c>tools/call</c>, <c>prompts/get</c> or <c>resources/read</c> is authorized against the access contract and attached
/// as an <see cref="McpCall"/>. A refusal is
/// a JSON-RPC error with the reason and class in <c>data</c> and the matching HTTP status, and it is audited (MS-F06,
/// MS-F10 structured denial).
/// </summary>
/// <param name="next">Next middleware.</param>
/// <param name="options">Connector options.</param>
public sealed class McpCallGuard(RequestDelegate next, IOptions<ConnectorOptions> options)
{
    private const string CallerKey = "mcp-server.caller";

    private readonly ConnectorOptions _options = options.Value;

    /// <summary>
    /// Returns the authenticated caller of a request, if any.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <returns>The caller, or <c>null</c>.</returns>
    public static McpCaller? CallerOf(HttpContext? http) => http?.Items[CallerKey] as McpCaller;

    /// <summary>
    /// Guards one request.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <param name="authenticator">Caller authentication.</param>
    /// <param name="authorizer">Capability authorization.</param>
    /// <param name="catalog">Governed tools.</param>
    /// <param name="context">Governed prompts and resources.</param>
    /// <param name="audit">Invocation audit.</param>
    /// <returns>A task completing with the response.</returns>
    public async Task InvokeAsync(
        HttpContext http, CallerAuthenticator authenticator, CapabilityAuthorizer authorizer, ToolCatalog catalog, ContextCatalog context, InvocationAudit audit)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<GuardedMcpEndpoint>() is null)
        {
            await next(http);
            return;
        }

        McpCaller? caller = null;
        string? method = null;
        string? tool = null;
        JsonNode? id = null;
        try
        {
            audit.EnsureAccepting();
            caller = await authenticator.AuthenticateAsync(http);
            http.Items[CallerKey] = caller;
            if (HttpMethods.IsPost(http.Request.Method))
            {
                var message = await ReadMessageAsync(http);
                id = message["id"];
                method = message["method"]?.GetValue<string>();
                IGovernedCapability? capability = null;
                switch (method)
                {
                    case "tools/call":
                        tool = Parameter(message, "name", method);
                        capability = catalog.Find(tool) ?? throw McpServerDenial.Invalid(McpServerReasons.ToolUnknown, $"Unknown tool '{tool}'.");
                        break;
                    case "prompts/get":
                        tool = Parameter(message, "name", method);
                        capability = context.FindPrompt(tool) ?? throw McpServerDenial.Invalid(McpServerReasons.ToolUnknown, $"Unknown prompt '{tool}'.");
                        break;
                    case "resources/read":
                        capability = context.FindResource(Parameter(message, "uri", method)) ?? throw McpServerDenial.Invalid(McpServerReasons.ToolUnknown, "Unknown resource.");
                        tool = capability.Name;
                        break;
                }

                if (capability is not null) (await authorizer.AuthorizeAsync(caller, capability, http.RequestAborted)).Attach(http);
            }
        }
        catch (McpServerDenial denial)
        {
            audit.RecordDenial(caller, method, tool, denial);
            McpServerTelemetry.Calls.Add(1, new(McpServerTelemetry.Tags.Tool, tool), new(McpServerTelemetry.Tags.Decision, denial.Decision), new(McpServerTelemetry.Tags.OutcomeClass, denial.Class));
            await WriteAsync(http, denial, id);
            return;
        }

        await next(http);
    }

    /// <summary>
    /// Reads a required string parameter of a request. A resource URI is never echoed, since it can carry identifiers.
    /// </summary>
    private static string Parameter(JsonObject message, string name, string method)
    {
        try
        {
            return message["params"]?[name]?.GetValue<string>() is { Length: > 0 } value
                ? value
                : throw McpServerDenial.Invalid(McpServerReasons.RequestInvalid, $"{method} needs a {name}.");
        }
        catch (InvalidOperationException)
        {
            throw McpServerDenial.Invalid(McpServerReasons.RequestInvalid, $"{method} needs a {name}.");
        }
    }

    /// <summary>
    /// Reads one JSON-RPC message (bounded) and rewinds the body for the MCP handler.
    /// </summary>
    private async Task<JsonObject> ReadMessageAsync(HttpContext http)
    {
        if (http.Request.ContentLength > _options.MaxRequestBytes) throw McpServerDenial.Invalid(McpServerReasons.RequestInvalid, "The request is too large.");
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > _options.MaxRequestBytes) throw McpServerDenial.Invalid(McpServerReasons.RequestInvalid, "The request is too large.");
            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        http.Request.Body = new MemoryStream(bytes, writable: false);
        try
        {
            return JsonNode.Parse(bytes) as JsonObject
                   ?? throw McpServerDenial.Invalid(McpServerReasons.RequestInvalid, "The request must be one JSON-RPC message (batches are not supported).");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw McpServerDenial.Invalid(McpServerReasons.RequestInvalid, "The request is not valid JSON-RPC.");
        }
    }

    /// <summary>
    /// Writes a refusal: status, challenge or retry headers, and the JSON-RPC error.
    /// </summary>
    private async Task WriteAsync(HttpContext http, McpServerDenial denial, JsonNode? id)
    {
        http.Response.StatusCode = denial.Status;
        if (denial.Status == StatusCodes.Status401Unauthorized)
        {
            var metadata = $"{http.Request.Scheme}://{http.Request.Host}{ProtectedResourceMetadata.PathFor(_options.Path)}";
            http.Response.Headers.WWWAuthenticate = $"Bearer error=\"invalid_token\", resource_metadata=\"{metadata}\"";
        }

        if (denial.RetryAfter is { } retry) http.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(denial.ToJsonRpc(id).ToJsonString(), http.RequestAborted);
    }
}
