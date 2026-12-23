using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Pipeline.Providers;

/// <summary>
/// An upstream adapter (ADR-0017 decision 3). It calls the provider with the binding's credential, never the agent's.
/// </summary>
public interface IModelProvider
{
    /// <summary>Adapter name used in bindings.</summary>
    string Adapter { get; }

    /// <summary>
    /// Runs a chat completion.
    /// </summary>
    /// <param name="binding">Binding.</param>
    /// <param name="request">Request; its output limit is already resolved.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The completion.</returns>
    /// <exception cref="UpstreamException">When the provider fails.</exception>
    Task<ChatCompletion> CompleteAsync(ProviderBinding binding, ChatRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Streams a chat completion. The adapter always asks the provider for final usage.
    /// </summary>
    /// <param name="binding">Binding.</param>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Stream events, ending with usage when the provider reports it.</returns>
    /// <exception cref="UpstreamException">When the provider fails before streaming starts.</exception>
    IAsyncEnumerable<ChatStreamEvent> StreamAsync(ProviderBinding binding, ChatRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Computes embeddings.
    /// </summary>
    /// <param name="binding">Binding.</param>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The embeddings.</returns>
    /// <exception cref="UpstreamException">When the provider fails.</exception>
    Task<EmbeddingResult> EmbedAsync(ProviderBinding binding, EmbeddingRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// One event of a streamed completion.
/// </summary>
/// <param name="Text">Text delta of choice 0.</param>
/// <param name="ToolCall">A tool call delta: index, and id, name and argument text as they arrive.</param>
/// <param name="FinishReason">Finish reason, on the last content event.</param>
/// <param name="Usage">Final usage.</param>
/// <param name="UpstreamModel">Model the provider reports, when it says.</param>
public sealed record ChatStreamEvent(
    string? Text = null,
    ToolCallDelta? ToolCall = null,
    string? FinishReason = null,
    TokenUsage? Usage = null,
    string? UpstreamModel = null);

/// <summary>
/// A tool call fragment in a stream.
/// </summary>
/// <param name="Index">Tool call index.</param>
/// <param name="Id">Call id, on the first fragment.</param>
/// <param name="Name">Function name, on the first fragment.</param>
/// <param name="Arguments">Argument text fragment.</param>
public sealed record ToolCallDelta(int Index, string? Id, string? Name, string? Arguments);

/// <summary>
/// How a provider call failed.
/// </summary>
public enum UpstreamFailure
{
    /// <summary>Unreachable, overloaded (429) or failing (5xx): another binding of the same model may be tried.</summary>
    Unavailable,

    /// <summary>The provider did not answer in time: another binding may be tried.</summary>
    Timeout,

    /// <summary>The provider refused the request (4xx other than 429): retrying elsewhere would not help.</summary>
    Refused,
}

/// <summary>
/// A provider call failure. Messages name the binding and status only, never provider bodies, which may echo input.
/// </summary>
/// <param name="failure">Failure class.</param>
/// <param name="message">Message.</param>
/// <param name="status">Provider HTTP status, when it answered.</param>
/// <param name="inner">Underlying failure.</param>
public sealed class UpstreamException(UpstreamFailure failure, string message, int? status = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Failure class.</summary>
    public UpstreamFailure Failure { get; } = failure;

    /// <summary>Provider HTTP status, when it answered.</summary>
    public int? Status { get; } = status;

    /// <summary>Whether another binding of the same model may be tried.</summary>
    public bool CanFailOver => Failure is UpstreamFailure.Unavailable or UpstreamFailure.Timeout;
}

/// <summary>
/// The adapters the gateway has, by name.
/// </summary>
/// <param name="providers">Registered adapters.</param>
public sealed class ModelProviderRegistry(IEnumerable<IModelProvider> providers)
{
    private readonly IReadOnlyDictionary<string, IModelProvider> _byName = providers.ToDictionary(p => p.Adapter, StringComparer.Ordinal);

    /// <summary>Adapter names.</summary>
    public IReadOnlySet<string> Names => _byName.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Returns a binding's adapter.
    /// </summary>
    /// <param name="binding">Binding (validated at startup, so its adapter exists).</param>
    /// <returns>The adapter.</returns>
    public IModelProvider For(ProviderBinding binding) => _byName[binding.Adapter];
}
