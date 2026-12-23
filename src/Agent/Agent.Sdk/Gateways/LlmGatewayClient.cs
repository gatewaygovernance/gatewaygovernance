using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Sdk.Identity;
using Agent.Sdk.Prompts;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Gateways;

/// <summary>
/// The agent's only model client (AR-F03): OpenAI-compatible chat completions at the LLM gateway, with the agent's
/// workload token, the person's token unchanged, and the prompt version (AR-I01). Streaming passes text through as the
/// gateway releases it (AR-N03); a refusal, before or during a stream, becomes a <see cref="GatewayRefusal"/>.
/// </summary>
/// <param name="http">HTTP client (base address: the LLM gateway, with the standard resilience policies).</param>
/// <param name="options">Agent options.</param>
/// <param name="credential">The agent's credential.</param>
public sealed class LlmGatewayClient(HttpClient http, IOptions<AgentOptions> options, IAgentCredential credential)
{
    /// <summary>Gateway name on refusals and spans.</summary>
    public const string GatewayName = "llm-gateway";

    private readonly AgentOptions _options = options.Value;

    /// <summary>
    /// Asks the model for the next message.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="prompt">The system prompt's version.</param>
    /// <param name="messages">The conversation so far, system prompt first.</param>
    /// <param name="tools">Tools the model may request.</param>
    /// <param name="onText">Receives text as it streams; <c>null</c> for a whole response.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reply.</returns>
    /// <exception cref="GatewayRefusal">When the gateway refuses or withholds the answer.</exception>
    public async Task<ModelReply> CompleteAsync(
        AgentCaller caller, PromptVersion prompt, IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolDefinition> tools,
        Func<string, Task>? onText, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = _options.Model,
            ["messages"] = new JsonArray([.. messages.Select(m => (JsonNode)m.ToJson())]),
        };
        if (tools.Count > 0) body["tools"] = new JsonArray([.. tools.Select(t => (JsonNode)t.ToJson())]);
        if (onText is not null)
        {
            body["stream"] = true;
            body["stream_options"] = new JsonObject { ["include_usage"] = true };
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await credential.GetTokenAsync(_options.LlmGateway.Scope, cancellationToken));
        request.Headers.TryAddWithoutValidation(_options.SubjectTokenHeader, caller.Token);
        request.Headers.TryAddWithoutValidation(_options.PromptVersionHeader, prompt.Reference);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) throw await RefusalAsync(response, cancellationToken);

        return onText is null
            ? Whole(JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!)
            : await StreamAsync(response, onText, cancellationToken);
    }

    /// <summary>
    /// Reads a whole completion.
    /// </summary>
    private static ModelReply Whole(JsonNode body)
    {
        var choice = body["choices"]![0]!;
        var message = choice["message"]!;
        var calls = message["tool_calls"]?.AsArray().Select(c => new ToolCall(
            c!["id"]!.GetValue<string>(), c["function"]!["name"]!.GetValue<string>(), c["function"]!["arguments"]?.GetValue<string>() ?? "{}")).ToList();
        return new ModelReply(
            new ChatMessage("assistant", message["content"]?.GetValue<string>(), calls is { Count: > 0 } ? calls : null),
            choice["finish_reason"]?.GetValue<string>(),
            body["usage"]?["total_tokens"]?.GetValue<long>() ?? 0);
    }

    /// <summary>
    /// Reads a streamed completion, passing text through and assembling tool calls from their deltas.
    /// </summary>
    private static async Task<ModelReply> StreamAsync(HttpResponseMessage response, Func<string, Task> onText, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)>();
        string? finish = null;
        long tokens = 0;
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
            var data = line[6..];
            if (data == "[DONE]") break;

            var chunk = JsonNode.Parse(data)!;
            if (chunk["error"] is { } error) throw Refusal(error, null);
            tokens = chunk["usage"]?["total_tokens"]?.GetValue<long>() ?? tokens;
            if (chunk["choices"]?.AsArray() is not [{ } choice, ..]) continue;

            finish = choice["finish_reason"]?.GetValue<string>() ?? finish;
            if (choice["delta"]?["content"]?.GetValue<string>() is { Length: > 0 } delta)
            {
                text.Append(delta);
                await onText(delta);
            }

            foreach (var call in choice["delta"]?["tool_calls"]?.AsArray() ?? [])
            {
                var index = call!["index"]?.GetValue<int>() ?? 0;
                var current = calls.TryGetValue(index, out var existing) ? existing : (string.Empty, string.Empty, new StringBuilder());
                current = (call["id"]?.GetValue<string>() ?? current.Item1, call["function"]?["name"]?.GetValue<string>() ?? current.Item2, current.Item3);
                current.Item3.Append(call["function"]?["arguments"]?.GetValue<string>());
                calls[index] = current;
            }
        }

        var toolCalls = calls.Values.Select(c => new ToolCall(c.Id, c.Name, c.Arguments.Length == 0 ? "{}" : c.Arguments.ToString())).ToList();
        return new ModelReply(new ChatMessage("assistant", text.Length == 0 ? null : text.ToString(), toolCalls.Count > 0 ? toolCalls : null), finish, tokens);
    }

    /// <summary>
    /// Reads the gateway's error body from a refused response.
    /// </summary>
    private static async Task<GatewayRefusal> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        JsonNode? error = null;
        try
        {
            error = JsonNode.Parse(text)?["error"];
        }
        catch (JsonException)
        {
        }

        return error is null
            ? new GatewayRefusal(GatewayName, "upstream_error", GatewayRefusal.ClassOf((int)response.StatusCode), $"The LLM gateway answered {(int)response.StatusCode}.")
            : Refusal(error, response.Headers.RetryAfter?.Delta, (int)response.StatusCode);
    }

    /// <summary>
    /// Converts an OpenAI-shaped error object.
    /// </summary>
    private static GatewayRefusal Refusal(JsonNode error, TimeSpan? retryAfter, int status = 403) => new(
        GatewayName,
        error["code"]?.GetValue<string>() ?? "upstream_error",
        error["class"]?.GetValue<string>() ?? GatewayRefusal.ClassOf(status),
        error["message"]?.GetValue<string>() ?? "The LLM gateway refused the call.",
        retryAfter);
}
