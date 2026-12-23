using System.Diagnostics;
using LlmGateway.Pipeline.Budgets;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Providers;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// Calls the provider with the binding's credential (never the agent's), failing over within the model. Streamed
/// calls are run by <see cref="IStreamingResponder"/> so completion inspection can hold each window back before
/// release.
/// </summary>
/// <param name="failover">Binding failover.</param>
/// <param name="streaming">Streaming responder.</param>
public sealed class UpstreamStage(ProviderFailover failover, IStreamingResponder streaming) : ILlmStage
{
    /// <inheritdoc />
    public int Order => StageOrder.Upstream;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (context.Chat is { Stream: true } streamed)
            {
                await streaming.StreamAsync(context, streamed);
            }
            else if (context.Chat is { } chat)
            {
                context.Completion = await failover.CallAsync(context, (provider, binding, ct) => provider.CompleteAsync(binding, chat, ct));
                context.Usage = context.Completion.Usage;
            }
            else
            {
                var request = context.Embedding ?? throw new InvalidOperationException("No request was parsed.");
                context.Embeddings = await failover.CallAsync(context, (provider, binding, ct) => provider.EmbedAsync(binding, request, ct));
                context.Usage = context.Embeddings.Usage;
            }
        }
        finally
        {
            context.UpstreamMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (context.Usage is { } usage && context.ServedBy?.Pricing is { } pricing) context.Cost = BudgetMath.Cost(pricing, usage);
        }

        await next(context);
    }
}

/// <summary>
/// Streams a chat completion to the agent, inspecting each window before release.
/// </summary>
public interface IStreamingResponder
{
    /// <summary>
    /// Streams the completion and records the answer and usage on the context.
    /// </summary>
    /// <param name="context">Call context.</param>
    /// <param name="request">Chat request.</param>
    /// <returns>A task completing when the stream ends.</returns>
    /// <exception cref="Errors.LlmRejection">When the stream is refused before or ended after it started.</exception>
    Task StreamAsync(LlmContext context, ChatRequest request);
}
