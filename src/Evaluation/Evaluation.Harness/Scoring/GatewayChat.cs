using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Evaluation.Harness.Scoring;

/// <summary>
/// The harness's one way to a model: a chat completion through the LLM gateway on the harness's own virtual key, never
/// a provider directly (EV-I03). The judge and the synthetic item generator both use it, so both are metered and
/// inspected by the gateway.
/// </summary>
internal static class GatewayChat
{
    /// <summary>
    /// Sends one system and one user message.
    /// </summary>
    /// <param name="http">HTTP client.</param>
    /// <param name="gateway">LLM gateway base address.</param>
    /// <param name="key">Virtual key.</param>
    /// <param name="model">Model.</param>
    /// <param name="temperature">Temperature.</param>
    /// <param name="seed">Seed.</param>
    /// <param name="system">System message.</param>
    /// <param name="user">User message.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reply text and the tokens it cost.</returns>
    /// <exception cref="HttpRequestException">When the gateway refuses or fails.</exception>
    public static async Task<(string Content, long Tokens)> CompleteAsync(
        HttpClient http, Uri gateway, string key, string model, double temperature, int seed, string system, string user, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = temperature,
            ["seed"] = seed,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(gateway, "v1/chat/completions")) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var reply = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!;
        return (reply["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? string.Empty, reply["usage"]?["total_tokens"]?.GetValue<long>() ?? 0);
    }
}
