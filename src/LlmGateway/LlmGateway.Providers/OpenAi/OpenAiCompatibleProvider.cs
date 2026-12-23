using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Providers.OpenAi;

/// <summary>
/// The <c>openai-compatible</c> adapter: OpenAI, Azure OpenAI (path and <c>api-version</c> through the binding) and
/// self-hosted servers such as vLLM, TGI and Ollama. Streams always ask for final usage
/// (<c>stream_options.include_usage</c>) so budgets settle on reported tokens.
/// </summary>
/// <param name="http">Provider HTTP plumbing.</param>
public sealed class OpenAiCompatibleProvider(ProviderHttp http) : IModelProvider
{
    /// <summary>Adapter name.</summary>
    public const string Name = "openai-compatible";

    /// <inheritdoc />
    public string Adapter => Name;

    /// <inheritdoc />
    public async Task<ChatCompletion> CompleteAsync(ProviderBinding binding, ChatRequest request, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(binding, binding.ChatPath ?? "chat/completions", OpenAiWire.ChatBody(binding, request, stream: false), stream: false, null, cancellationToken);
        var body = await ReadJsonAsync(response, binding, cancellationToken);
        return OpenAiWire.ParseCompletion(body, binding);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(ProviderBinding binding, ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(binding, binding.ChatPath ?? "chat/completions", OpenAiWire.ChatBody(binding, request, stream: true), stream: true, null, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") yield break;

            JsonNode? chunk;
            try
            {
                chunk = JsonNode.Parse(data);
            }
            catch (JsonException ex)
            {
                throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} sent a malformed stream event.", inner: ex);
            }

            foreach (var streamEvent in OpenAiWire.ParseChunk(chunk)) yield return streamEvent;
        }
    }

    /// <inheritdoc />
    public async Task<EmbeddingResult> EmbedAsync(ProviderBinding binding, EmbeddingRequest request, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = binding.UpstreamModel,
            ["input"] = new JsonArray([.. request.Inputs.Select(i => (JsonNode?)JsonValue.Create(i))]),
        };
        if (request.Dimensions is { } dimensions) body["dimensions"] = dimensions;

        using var response = await http.SendAsync(binding, binding.EmbeddingsPath ?? "embeddings", body, stream: false, null, cancellationToken);
        var json = await ReadJsonAsync(response, binding, cancellationToken);
        var vectors = (json["data"] as JsonArray ?? [])
            .OrderBy(d => d?["index"]?.GetValue<int>() ?? 0)
            .Select(d => (d?["embedding"] as JsonArray ?? []).Select(v => v!.GetValue<float>()).ToArray())
            .ToList();
        if (vectors.Count != request.Inputs.Count) throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned {vectors.Count} embeddings for {request.Inputs.Count} inputs.");
        var usage = json["usage"] is JsonObject u ? new TokenUsage(u["prompt_tokens"]?.GetValue<long>() ?? 0, 0) : null;
        return new EmbeddingResult(json["model"]?.GetValue<string>() ?? binding.UpstreamModel, vectors, usage);
    }

    /// <summary>
    /// Reads a JSON response body, treating malformed JSON as a provider failure.
    /// </summary>
    private static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response, ProviderBinding binding, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))
                   ?? throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned an empty body.");
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned malformed JSON.", inner: ex);
        }
    }
}
