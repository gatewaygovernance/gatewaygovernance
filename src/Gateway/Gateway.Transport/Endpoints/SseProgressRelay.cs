using System.Text.Json.Nodes;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Microsoft.AspNetCore.Http;

namespace Gateway.Transport.Endpoints;

/// <summary>
/// Streams progress to the agent on the POST response (streamable HTTP): the first notification switches the response
/// to Server-Sent Events, and the final JSON-RPC response then follows as the last event. At most
/// <see cref="MaxNotifications"/> are sent per call, so a chatty server cannot flood the agent.
/// </summary>
/// <param name="http">HTTP context.</param>
/// <param name="agentToken">The agent's progress token, echoed on every notification.</param>
public sealed class SseProgressRelay(HttpContext http, JsonNode agentToken) : IProgressRelay
{
    /// <summary>Most notifications relayed for one call.</summary>
    public const int MaxNotifications = 100;

    private int _sent;

    /// <inheritdoc />
    public bool Started { get; private set; }

    /// <inheritdoc />
    public bool Exhausted => _sent >= MaxNotifications;

    /// <summary>
    /// Returns a relay when the request asks for progress and the agent accepts a streamed response.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <param name="request">Parsed request.</param>
    /// <returns>The relay, or <c>null</c>.</returns>
    public static SseProgressRelay? For(HttpContext http, JsonRpcRequest request)
    {
        if (request.Id is null || request.Params?["_meta"]?["progressToken"] is not JsonValue token) return null;
        return http.Request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)
            ? new SseProgressRelay(http, token.DeepClone())
            : null;
    }

    /// <inheritdoc />
    public async Task SendAsync(JsonNode progress, JsonNode? total, string? message)
    {
        if (Exhausted) return;
        _sent++;

        var parameters = new JsonObject { ["progressToken"] = agentToken.DeepClone(), ["progress"] = progress.DeepClone() };
        if (total is not null) parameters["total"] = total.DeepClone();
        if (message is not null) parameters["message"] = message;
        await WriteEventAsync(new JsonObject { ["jsonrpc"] = JsonRpcConstants.Version, ["method"] = "notifications/progress", ["params"] = parameters });
    }

    /// <summary>
    /// Writes the call's final response (result or error) as the last event.
    /// </summary>
    /// <param name="body">JSON-RPC response.</param>
    /// <returns>A task completing when written.</returns>
    public Task WriteFinalAsync(JsonNode body) => WriteEventAsync(body);

    /// <summary>
    /// Starts the stream if needed and writes one event.
    /// </summary>
    private async Task WriteEventAsync(JsonNode message)
    {
        if (!Started)
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            Started = true;
        }

        await http.Response.WriteAsync($"event: message\ndata: {message.ToJsonString()}\n\n", http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }
}
