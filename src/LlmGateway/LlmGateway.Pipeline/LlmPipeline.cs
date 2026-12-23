using System.Text.Json;
using LlmGateway.Pipeline.Model;

namespace LlmGateway.Pipeline;

/// <summary>
/// Continues the pipeline.
/// </summary>
/// <param name="context">Call context.</param>
/// <returns>A task completing when the rest of the pipeline has run.</returns>
public delegate Task LlmDelegate(LlmContext context);

/// <summary>
/// One pipeline stage (ADR-0017 decision 2). Stages run in <see cref="Order"/>; a stage refuses by throwing
/// <see cref="Errors.LlmRejection"/>.
/// </summary>
public interface ILlmStage
{
    /// <summary>Position (see <see cref="StageOrder"/>).</summary>
    int Order { get; }

    /// <summary>
    /// Runs the stage.
    /// </summary>
    /// <param name="context">Call context.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <returns>A task completing when the stage and the rest have run.</returns>
    Task InvokeAsync(LlmContext context, LlmDelegate next);
}

/// <summary>
/// Stage positions, mirroring the MCP gateway so operators reason about one shape.
/// </summary>
public static class StageOrder
{
    /// <summary>Audit, outermost.</summary>
    public const int Audit = 0;

    /// <summary>Credential and subject token.</summary>
    public const int Identity = 100;

    /// <summary>Effective policy.</summary>
    public const int Policy = 200;

    /// <summary>Operator enforcement.</summary>
    public const int Enforcement = 300;

    /// <summary>Parsing, limits and refused features.</summary>
    public const int Validation = 400;

    /// <summary>Model routing and content the model accepts.</summary>
    public const int Routing = 500;

    /// <summary>Rate ceilings.</summary>
    public const int RateLimit = 600;

    /// <summary>Budget reservation and settlement.</summary>
    public const int Budget = 700;

    /// <summary>Prompt inspection.</summary>
    public const int PromptInspection = 800;

    /// <summary>Completion inspection (wraps the upstream call).</summary>
    public const int CompletionInspection = 850;

    /// <summary>The provider call, innermost.</summary>
    public const int Upstream = 900;
}

/// <summary>
/// Parses an inbound surface's requests into the internal shape and writes its responses (ADR-0017 decision 3).
/// </summary>
public interface IInboundSurface
{
    /// <summary>
    /// Parses a chat request, refusing unknown fields and provider-hosted features.
    /// </summary>
    /// <param name="body">Request body.</param>
    /// <returns>The request and the provider-hosted features it asks for.</returns>
    (ChatRequest Request, IReadOnlyList<string> RefusedFeatures) ParseChat(JsonElement body);

    /// <summary>
    /// Parses an embeddings request.
    /// </summary>
    /// <param name="body">Request body.</param>
    /// <returns>The request.</returns>
    EmbeddingRequest ParseEmbeddings(JsonElement body);
}

/// <summary>
/// Runs the registered stages in order.
/// </summary>
public sealed class LlmPipeline
{
    private readonly LlmDelegate _entry;

    /// <summary>
    /// Builds the chain.
    /// </summary>
    /// <param name="stages">Registered stages.</param>
    public LlmPipeline(IEnumerable<ILlmStage> stages)
    {
        LlmDelegate next = _ => Task.CompletedTask;
        foreach (var stage in stages.OrderByDescending(s => s.Order))
        {
            var inner = next;
            next = context => stage.InvokeAsync(context, inner);
        }

        _entry = next;
    }

    /// <summary>
    /// Runs the pipeline.
    /// </summary>
    /// <param name="context">Call context.</param>
    /// <returns>A task completing when every stage has run.</returns>
    public Task RunAsync(LlmContext context) => _entry(context);
}
