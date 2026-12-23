using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Identity.Forwarding;
using Microsoft.Extensions.Options;
using Platform.Observability;
using Platform.Policy;

namespace Gateway.Routing.Backend;

/// <summary>
/// A backend's reply to one message.
/// </summary>
/// <param name="Status">HTTP status.</param>
/// <param name="Body">JSON-RPC response object, when the backend returned one (also on 4xx in the modern era).</param>
/// <param name="Headers">Response headers.</param>
public sealed record BackendReply(HttpStatusCode Status, JsonObject? Body, HttpResponseHeaders Headers)
{
    /// <summary>
    /// The JSON-RPC error code in the body, if any.
    /// </summary>
    public int? ErrorCode => Body?["error"]?["code"] is JsonValue code && code.TryGetValue<int>(out var value) ? value : null;
}

/// <summary>
/// One streamable HTTP exchange with a backend MCP server: endpoint policy (HTTPS unless explicitly allowed),
/// credential forwarding, timeouts, size limits, JSON or SSE responses, and the per-server circuit breaker. Transport
/// failures become content-free 502 rejections. Protocol semantics live in <see cref="McpBackendClient"/>.
/// A server's registered bounds (MS-F09) tighten the timeout, size and item limits, never loosen them; a reply over a
/// size or item bound is refused with <c>upstream_bound_exceeded</c> rather than truncated.
/// </summary>
/// <param name="httpClients">HTTP client factory (named client <see cref="ClientName"/>, mTLS).</param>
/// <param name="forwarder">Credential forwarder.</param>
/// <param name="backendOptions">Backend options (timeouts, limits).</param>
/// <param name="circuits">Per-server circuit breaker.</param>
public sealed class BackendTransport(
    IHttpClientFactory httpClients,
    CredentialForwarder forwarder,
    IOptions<BackendOptions> backendOptions,
    BackendCircuitBreaker circuits)
{
    /// <summary>Named HTTP client used for backend calls.</summary>
    public const string ClientName = "mcp-backend";

    /// <summary>
    /// Sends one JSON-RPC request or notification and reads the reply.
    /// </summary>
    /// <param name="server">Target server.</param>
    /// <param name="method">JSON-RPC method.</param>
    /// <param name="parameters">Parameters, if any.</param>
    /// <param name="headers">MCP request headers (protocol version, session, mirrored values).</param>
    /// <param name="capability">Capability the call is for (its minimum exchange scope applies).</param>
    /// <param name="context">Gateway request context (credentials, cancellation).</param>
    /// <param name="notification">Send as a notification (no id, no body expected).</param>
    /// <param name="onProgress">Receives progress notifications from a streamed response, if given (MS-N07).</param>
    /// <returns>The reply.</returns>
    /// <exception cref="GatewayRejection">502 when the backend is unreachable, times out or answers malformed data.</exception>
    public async Task<BackendReply> SendAsync(
        CatalogServerDto server,
        string method,
        JsonObject? parameters,
        IReadOnlyDictionary<string, string> headers,
        ICatalogCapabilityDto capability,
        GatewayContext context,
        bool notification = false,
        Func<JsonObject, Task>? onProgress = null)
    {
        var limits = backendOptions.Value;
        var bounds = ServerBounds.For(server, limits);
        circuits.EnsureClosed(server.Key);
        var endpoint = ValidatedEndpoint(server, limits);
        var requestId = Guid.NewGuid().ToString("N");
        var message = new JsonRpcRequest(notification ? null : JsonValue.Create(requestId), method, parameters).ToJson();

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        TraceContextPropagation.Inject(request);
        await forwarder.ApplyAsync(request, server, capability, context, context.Http.RequestAborted);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.Http.RequestAborted);
        timeout.CancelAfter(bounds.Timeout);
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await httpClients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode >= 500) circuits.RecordFailure(server.Key);
            else circuits.RecordSuccess(server.Key);

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (notification || response.StatusCode == HttpStatusCode.Accepted || mediaType is not ("application/json" or "text/event-stream"))
            {
                return new BackendReply(response.StatusCode, null, response.Headers);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var body = mediaType == "text/event-stream"
                ? await SseResponseReader.ReadResponseAsync(stream, requestId, bounds.MaxResponseBytes, timeout.Token, onProgress)
                : await ReadJsonAsync(stream, bounds.MaxResponseBytes, timeout.Token);
            if (bounds.MaxItems is { } maxItems && ServerBounds.ItemCount(body) > maxItems) throw BoundExceeded(server, "max_items", $"returned more than {maxItems} items");
            return new BackendReply(response.StatusCode, body, response.Headers);
        }
        catch (ResponseTooLargeException) when (!context.Http.RequestAborted.IsCancellationRequested)
        {
            throw BoundExceeded(server, "max_response_bytes", $"returned more than {bounds.MaxResponseBytes} bytes");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException
                                   && !context.Http.RequestAborted.IsCancellationRequested)
        {
            circuits.RecordFailure(server.Key);
            throw Failure(server, "is unreachable or timed out");
        }
        finally
        {
            GatewayTelemetry.AddUpstream(context.Items, Stopwatch.GetElapsedTime(started));
        }
    }

    /// <summary>
    /// Builds a backend failure rejection (502) without exposing backend details.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="what">What went wrong, phrased after the server name.</param>
    /// <param name="reason">Machine-readable reason.</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection Failure(CatalogServerDto server, string what, string reason = GatewayReasons.BackendUnavailable) =>
        new(502, GatewayErrorCodes.BackendError, reason, $"Server '{server.Key}' {what}.");

    /// <summary>
    /// Builds the rejection for a reply over a bound, and marks the span.
    /// </summary>
    private static GatewayRejection BoundExceeded(CatalogServerDto server, string bound, string what)
    {
        Activity.Current?.SetTag("mcp.backend.bound_exceeded", bound);
        return Failure(server, what, GatewayReasons.UpstreamBoundExceeded);
    }

    /// <summary>
    /// Reads a JSON body up to the size limit.
    /// </summary>
    private static async Task<JsonObject?> ReadJsonAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new ResponseTooLargeException();
            buffer.Write(chunk, 0, read);
        }

        return buffer.Length == 0 ? null : JsonNode.Parse(buffer.ToArray()) as JsonObject;
    }

    /// <summary>
    /// Returns the backend endpoint after enforcing HTTPS (unless explicitly allowed for development).
    /// </summary>
    private static Uri ValidatedEndpoint(CatalogServerDto server, BackendOptions options)
    {
        var endpoint = new Uri(server.Endpoint);
        return endpoint.Scheme == Uri.UriSchemeHttps || options.AllowInsecureBackends
            ? endpoint
            : throw Failure(server, "is not an HTTPS endpoint");
    }
}
