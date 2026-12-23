using System.Text.Json.Nodes;
using System.Text.Json;
using LlmGateway.Host.Surfaces;
using LlmGateway.Pipeline;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;
using LlmGateway.Pipeline.Stages;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace LlmGateway.Host;

/// <summary>
/// The agent-facing endpoints (OpenAI-compatible): <c>POST /v1/chat/completions</c>, <c>POST /v1/embeddings</c> and
/// <c>GET /v1/models</c>. Every call, including a malformed or oversized one, runs through the audited pipeline.
/// </summary>
public static class LlmEndpoints
{
    /// <summary>Service key of the pipeline that stops after enforcement (model listing).</summary>
    public const string DiscoveryPipeline = "discovery";

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    /// <returns>The application.</returns>
    public static WebApplication MapLlmEndpoints(this WebApplication app)
    {
        app.MapPost("/v1/chat/completions", (HttpContext http, LlmPipeline pipeline, OpenAiSurface surface) => HandleAsync(http, LlmOperations.Chat, pipeline, surface))
            .WithTags("Models").WithSummary("Chat completion (OpenAI wire format, streaming or not)")
            .WithDescription("The OpenAI Chat Completions request and response, routed to the bound provider for the requested catalog model. See docs/api/llm-gateway.md.");
        app.MapPost("/v1/embeddings", (HttpContext http, LlmPipeline pipeline, OpenAiSurface surface) => HandleAsync(http, LlmOperations.Embeddings, pipeline, surface))
            .WithTags("Models").WithSummary("Embeddings (OpenAI wire format)");
        app.MapGet("/v1/models", ListModelsAsync).WithTags("Models").WithSummary("Models the calling agent may use");
        return app;
    }

    /// <summary>
    /// Runs a call and writes its response or refusal.
    /// </summary>
    private static async Task HandleAsync(HttpContext http, string operation, LlmPipeline pipeline, OpenAiSurface surface)
    {
        var context = new LlmContext(http, operation, await ReadBodyAsync(http), surface);
        try
        {
            await pipeline.RunAsync(context);
            if (http.Response.HasStarted) return;
            await WriteJsonAsync(http, operation == LlmOperations.Chat ? OpenAiResponses.Completion(context) : OpenAiResponses.Embeddings(context));
        }
        catch (LlmRejection rejection)
        {
            await WriteErrorAsync(http, rejection);
        }
        catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            await WriteErrorAsync(http, new LlmRejection(500, LlmReasons.InternalError, "The gateway failed to process the request."));
        }
    }

    /// <summary>
    /// Lists the caller's allowlisted models, after identity, policy and enforcement, for the principal of the policy the
    /// caller was bound to.
    /// </summary>
    private static async Task ListModelsAsync(
        HttpContext http,
        [FromKeyedServices(DiscoveryPipeline)] LlmPipeline pipeline,
        OpenAiSurface surface,
        CachedModelAllowlist allowlists)
    {
        var context = new LlmContext(http, LlmOperations.Models, default, surface);
        try
        {
            await pipeline.RunAsync(context);
            var allowlist = await allowlists.GetAsync(context.RequiredPolicy.PrincipalId, http.RequestAborted);
            await WriteJsonAsync(http, OpenAiResponses.Models(allowlist));
        }
        catch (LlmRejection rejection)
        {
            await WriteErrorAsync(http, rejection);
        }
        catch (Platform.Policy.Client.PolicyUnavailableException)
        {
            await WriteErrorAsync(http, LlmRejection.Unavailable(LlmReasons.PolicyUnavailable, "The model allowlist is temporarily unavailable."));
        }
    }

    /// <summary>
    /// Reads the body as JSON. A body that is too large or not JSON is noted for the validation stage, so the refusal
    /// is audited like any other.
    /// </summary>
    private static async Task<JsonElement> ReadBodyAsync(HttpContext http)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            http.Items[ValidationStage.BodyProblemItem] = LlmRejection.Invalid(LlmReasons.RequestInvalid, "The body is not valid JSON.");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            http.Items[ValidationStage.BodyProblemItem] = new LlmRejection(413, LlmReasons.RequestTooLarge, "The request body is too large.");
        }

        return default;
    }

    /// <summary>
    /// Writes a refusal in the OpenAI error shape.
    /// </summary>
    private static async Task WriteErrorAsync(HttpContext http, LlmRejection rejection)
    {
        if (http.Response.HasStarted) return;
        http.Response.StatusCode = rejection.Status;
        if (rejection.RetryAfter is { } retryAfter) http.Response.Headers.RetryAfter = OpenAiResponses.RetryAfter(retryAfter);
        if (rejection.Status == StatusCodes.Status401Unauthorized) http.Response.Headers.WWWAuthenticate = "Bearer";
        await WriteJsonAsync(http, OpenAiResponses.Error(rejection));
    }

    /// <summary>
    /// Writes a JSON body in one buffer with its length, rather than as a chunked stream: responses are small, and one
    /// write keeps a call to a single round trip.
    /// </summary>
    private static Task WriteJsonAsync(HttpContext http, JsonNode body)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(body.ToJsonString());
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.ContentLength = bytes.Length;
        return http.Response.Body.WriteAsync(bytes, http.RequestAborted).AsTask();
    }

    /// <summary>
    /// Applies the body size limit to the request.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <param name="maxBytes">Limit.</param>
    public static void LimitBody(HttpContext http, long maxBytes)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = maxBytes;
    }
}
