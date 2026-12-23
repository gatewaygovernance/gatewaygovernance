using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Transport.Handlers;
using Gateway.Transport.Pipeline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Gateway.Transport.Endpoints;

/// <summary>
/// The MCP streamable HTTP endpoint (MG-F03): <c>POST /mcp</c> for client messages in both protocol eras, and
/// <c>DELETE /mcp</c> to end a legacy session. <c>GET /mcp</c> (the legacy server-initiated stream, removed in
/// 2026-07-28) returns 405. A request carrying an <c>Origin</c> that is not allowed is refused with 403 before anything
/// else (DNS-rebinding protection). Every request is authenticated by the pipeline; there is no anonymous MCP access.
/// </summary>
public static class McpEndpoints
{
    /// <summary>Endpoint path.</summary>
    public const string Path = "/mcp";

    /// <summary>
    /// Maps the MCP endpoints and the protected-resource metadata.
    /// </summary>
    /// <param name="app">Route builder.</param>
    /// <returns>The route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapMcpEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, PostAsync).WithTags("MCP")
            .WithSummary("Send an MCP JSON-RPC message (Streamable HTTP)")
            .WithDescription("One JSON-RPC request, notification or response per POST, as an agent (actor token) on behalf of a subject. Answers application/json or text/event-stream. See docs/api/mcp-gateway.md.");
        app.MapDelete(Path, DeleteAsync).WithTags("MCP").WithSummary("End an MCP session");
        app.MapGet(Path, (HttpContext http) =>
        {
            http.Response.Headers.Allow = "POST, DELETE";
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        }).WithTags("MCP").WithSummary("Not supported: the gateway opens no server-initiated stream (405)");
        app.MapProtectedResourceMetadata();
        return app;
    }

    /// <summary>
    /// Handles one client message.
    /// </summary>
    private static async Task PostAsync(HttpContext http, McpRequestExecutor executor, IOptions<GatewayOptions> options)
    {
        if (await RefuseOriginAsync(http, options.Value)) return;
        if (!AcceptsJson(http.Request))
        {
            Refused("not_acceptable");
            http.Response.StatusCode = StatusCodes.Status406NotAcceptable;
            return;
        }

        var body = await ReadBodyAsync(http, options.Value.MaxRequestBytes);
        if (body is null)
        {
            Refused("request_too_large");
            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var parsed = JsonRpcParser.Parse(body);
        if (parsed.Error is not null)
        {
            Refused("request_invalid");
            await McpRequestExecutor.WriteAsync(http, StatusCodes.Status400BadRequest, parsed.Error.ToJson());
            return;
        }

        if (parsed.IsClientResponse || parsed.Request!.Method.StartsWith(McpMethodRegistry.InternalPrefix, StringComparison.Ordinal))
        {
            // The gateway sends no server-to-client requests, so client responses are acknowledged and dropped;
            // internal pseudo-methods cannot be invoked over POST.
            if (!parsed.IsClientResponse) Refused("internal_method");
            http.Response.StatusCode = parsed.IsClientResponse ? StatusCodes.Status202Accepted : StatusCodes.Status400BadRequest;
            return;
        }

        await executor.ExecuteAsync(http, parsed.Request);
    }

    /// <summary>
    /// Terminates the caller's session after authenticating and checking the session binding.
    /// </summary>
    private static async Task DeleteAsync(HttpContext http, McpRequestExecutor executor, IOptions<GatewayOptions> options)
    {
        if (await RefuseOriginAsync(http, options.Value)) return;
        await executor.ExecuteAsync(http, new JsonRpcRequest(null, SessionTerminateHandler.MethodName, null));
        if (http.Response.StatusCode == StatusCodes.Status202Accepted)
        {
            http.Response.StatusCode = StatusCodes.Status204NoContent;
        }
    }

    /// <summary>
    /// Counts a request refused before the pipeline (<see cref="GatewayTelemetry.EarlyRefusals"/>).
    /// </summary>
    private static void Refused(string reason) => GatewayTelemetry.EarlyRefusals.Add(1, new KeyValuePair<string, object?>("reason", reason));

    /// <summary>
    /// Refuses a request whose <c>Origin</c> header is present and not allowed (403 with an id-less JSON-RPC error).
    /// </summary>
    /// <returns><c>true</c> when the request was refused.</returns>
    private static async Task<bool> RefuseOriginAsync(HttpContext http, GatewayOptions options)
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin) || options.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)) return false;
        Refused("origin_refused");

        var rejection = GatewayRejection.Forbidden(GatewayReasons.OriginNotAllowed, "The request origin is not allowed.");
        var traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? string.Empty;
        await McpRequestExecutor.WriteAsync(http, StatusCodes.Status403Forbidden, rejection.ToResponse(null, traceId).ToJson());
        return true;
    }

    /// <summary>
    /// Returns whether the client accepts JSON responses (required by the transport).
    /// </summary>
    private static bool AcceptsJson(HttpRequest request)
    {
        var accept = request.Headers.Accept.ToString();
        return string.IsNullOrEmpty(accept)
               || MediaTypeHeaderValue.ParseList(request.Headers.Accept).Any(m =>
                   m.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) || m.MatchesAllTypes);
    }

    /// <summary>
    /// Reads the body up to a size limit.
    /// </summary>
    /// <returns>The body text, or <c>null</c> when it exceeds the limit.</returns>
    private static async Task<string?> ReadBodyAsync(HttpContext http, int maxBytes)
    {
        if (http.Request.ContentLength > maxBytes) return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
