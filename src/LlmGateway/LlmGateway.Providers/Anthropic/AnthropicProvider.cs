using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Providers.Anthropic;

/// <summary>
/// The <c>anthropic</c> adapter: Anthropic Messages (<c>POST /v1/messages</c>). System and developer messages become
/// the top-level <c>system</c> text, tool calls and results become <c>tool_use</c> and <c>tool_result</c> blocks, and
/// usage maps input, cache reads and output. The binding's credential is sent as <c>x-api-key</c> by default.
/// Anthropic has no embeddings endpoint, so embeddings are refused.
/// </summary>
/// <param name="http">Provider HTTP plumbing.</param>
public sealed class AnthropicProvider(ProviderHttp http) : IModelProvider
{
    /// <summary>Adapter name.</summary>
    public const string Name = "anthropic";

    /// <summary>API version header value.</summary>
    public const string ApiVersion = "2023-06-01";

    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string> { ["anthropic-version"] = ApiVersion };

    /// <inheritdoc />
    public string Adapter => Name;

    /// <inheritdoc />
    public async Task<ChatCompletion> CompleteAsync(ProviderBinding binding, ChatRequest request, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(binding, binding.ChatPath ?? "messages", AnthropicWire.Body(binding, request, stream: false), stream: false, Headers, cancellationToken);
        JsonNode body;
        try
        {
            body = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) ?? throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned an empty body.");
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned malformed JSON.", inner: ex);
        }

        return AnthropicWire.ParseMessage(body, binding);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(ProviderBinding binding, ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(binding, binding.ChatPath ?? "messages", AnthropicWire.Body(binding, request, stream: true), stream: true, Headers, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var state = new AnthropicWire.StreamState();
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            JsonNode? data;
            try
            {
                data = JsonNode.Parse(line[5..].Trim());
            }
            catch (JsonException ex)
            {
                throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} sent a malformed stream event.", inner: ex);
            }

            foreach (var streamEvent in state.Parse(data)) yield return streamEvent;
            if (state.Done) yield break;
        }
    }

    /// <inheritdoc />
    public Task<EmbeddingResult> EmbedAsync(ProviderBinding binding, EmbeddingRequest request, CancellationToken cancellationToken) =>
        throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} uses the anthropic adapter, which has no embeddings.");
}
