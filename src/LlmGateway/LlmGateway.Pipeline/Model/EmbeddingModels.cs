namespace LlmGateway.Pipeline.Model;

/// <summary>
/// An embeddings request in the internal shape.
/// </summary>
/// <param name="Model">Requested model: a catalog key, optionally pinned as <c>key@version</c>.</param>
/// <param name="Inputs">Texts to embed.</param>
/// <param name="Dimensions">Requested dimensions, passed through.</param>
public sealed record EmbeddingRequest(string Model, IReadOnlyList<string> Inputs, int? Dimensions = null);

/// <summary>
/// A provider's embeddings.
/// </summary>
/// <param name="UpstreamModel">Model the provider reports it used.</param>
/// <param name="Vectors">One vector per input, in input order.</param>
/// <param name="Usage">Usage, when reported.</param>
public sealed record EmbeddingResult(string UpstreamModel, IReadOnlyList<float[]> Vectors, TokenUsage? Usage);
