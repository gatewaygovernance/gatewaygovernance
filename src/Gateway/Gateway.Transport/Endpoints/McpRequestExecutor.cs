using System.Diagnostics;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Transport.Pipeline;
using Gateway.Transport.Protocol;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Policy.Client;

namespace Gateway.Transport.Endpoints;

/// <summary>
/// Runs one JSON-RPC request through the pipeline and writes the HTTP response, translating rejections into status
/// codes plus structured JSON-RPC errors. Unexpected failures never leak details to the caller. Results are shaped for
/// the request's protocol era (<see cref="ResultShaper"/>); a handler that streamed its own response (subscriptions)
/// has already written it.
/// </summary>
/// <param name="pipeline">The gateway pipeline.</param>
/// <param name="shaper">Era-specific result shaping.</param>
/// <param name="options">Gateway options.</param>
/// <param name="logger">Logger.</param>
public sealed class McpRequestExecutor(McpPipeline pipeline, ResultShaper shaper, IOptions<GatewayOptions> options, ILogger<McpRequestExecutor> logger)
{
    /// <summary>
    /// Executes the request and writes the response.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <param name="request">Parsed request.</param>
    /// <returns>A task completing when the response is written.</returns>
    public async Task ExecuteAsync(HttpContext http, JsonRpcRequest request)
    {
        var traceId = Activity.Current?.TraceId.ToString() ?? ActivityTraceId.CreateRandom().ToString();
        var context = new GatewayContext(http, request, traceId) { Progress = SseProgressRelay.For(http, request) };
        try
        {
            var response = await pipeline.InvokeAsync(context);
            if (http.Response.HasStarted && !Streaming(context)) return;
            if (response is null)
            {
                http.Response.StatusCode = StatusCodes.Status202Accepted;
                return;
            }

            await RespondAsync(context, StatusFor(context, response), shaper.Shape(context, response).ToJson());
        }
        catch (GatewayRejection rejection) when (Streaming(context))
        {
            await RespondAsync(context, rejection.HttpStatus, rejection.ToResponse(request.Id, traceId).ToJson());
        }
        catch (GatewayRejection rejection)
        {
            var metadata = $"resource_metadata=\"{options.Value.PublicBaseUrl.TrimEnd('/')}{ProtectedResourceMetadata.Path}\"";
            if (rejection.HttpStatus == StatusCodes.Status401Unauthorized)
            {
                http.Response.Headers.WWWAuthenticate = $"Bearer {metadata}";
            }
            else if (rejection.Reason == GatewayReasons.ScopeInsufficient)
            {
                // RFC 6750 §3.1 step-up challenge; the required scopes are listed in the resource metadata.
                http.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", {metadata}";
            }

            if (rejection.RetryAfter is { } retryAfter)
            {
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            await WriteAsync(http, rejection.HttpStatus, rejection.ToResponse(request.Id, traceId).ToJson());
        }
        catch (PolicyUnavailableException ex)
        {
            logger.LogWarning(ex, "Policy unavailable; failing closed (trace {TraceId}).", traceId);
            var rejection = GatewayRejection.Unavailable(GatewayReasons.PolicyUnavailable, "Policy is temporarily unavailable.");
            await WriteAsync(http, rejection.HttpStatus, rejection.ToResponse(request.Id, traceId).ToJson());
        }
        catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(ex, "Unhandled gateway error (trace {TraceId}).", traceId);
            var error = JsonRpcResponse.Failure(request.Id, new JsonRpcError(JsonRpcConstants.InternalError, "Internal error.", new JsonObject { ["traceId"] = traceId }));
            await WriteAsync(http, StatusCodes.Status500InternalServerError, error.ToJson());
        }
    }

    /// <summary>
    /// Whether progress has been streamed, so the response continues on the event stream.
    /// </summary>
    private static bool Streaming(GatewayContext context) => context.Progress is SseProgressRelay { Started: true };

    /// <summary>
    /// Writes the final response: as the last event once progress was streamed, otherwise as a JSON body.
    /// </summary>
    private static Task RespondAsync(GatewayContext context, int status, JsonNode body) =>
        context.Progress is SseProgressRelay { Started: true } relay ? relay.WriteFinalAsync(body) : WriteAsync(context.Http, status, body);

    /// <summary>
    /// HTTP status for a JSON-RPC response. On modern revisions an unknown method is 404 and the specification's
    /// request-validation errors (including those relayed from a backend) are 400; everything else is 200.
    /// </summary>
    private static int StatusFor(GatewayContext context, JsonRpcResponse response) =>
        (context.IsStateless, response.Error?.Code) switch
        {
            (true, JsonRpcConstants.MethodNotFound) => StatusCodes.Status404NotFound,
            (true, GatewayErrorCodes.HeaderMismatch or GatewayErrorCodes.MissingRequiredClientCapability or GatewayErrorCodes.UnsupportedProtocolVersion) => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status200OK,
        };

    /// <summary>
    /// Writes a JSON body with the given status.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <param name="status">Status code.</param>
    /// <param name="body">JSON body.</param>
    /// <returns>A task completing when written.</returns>
    public static Task WriteAsync(HttpContext http, int status, JsonNode body)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json";
        return http.Response.WriteAsync(body.ToJsonString(), http.RequestAborted);
    }
}
