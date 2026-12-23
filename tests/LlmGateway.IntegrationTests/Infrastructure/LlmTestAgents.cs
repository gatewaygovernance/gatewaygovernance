using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Platform.Audit;
using Platform.Policy;

namespace LlmGateway.IntegrationTests.Infrastructure;

/// <summary>
/// Test agents and calls.
/// </summary>
public static class LlmTestAgents
{
    /// <summary>
    /// An active production agent.
    /// </summary>
    /// <param name="principal">Identity principal.</param>
    /// <param name="tier">Risk tier.</param>
    /// <param name="budgets">Contract budgets.</param>
    /// <returns>The policy.</returns>
    public static EffectivePolicyDto Agent(string principal, int tier = 2, IReadOnlyList<PolicyBudgetDto>? budgets = null) => new(
        Guid.NewGuid(),
        $"agent-{principal}",
        $"Agent {principal}",
        "active",
        "prod",
        principal,
        Guid.NewGuid(),
        Guid.NewGuid(),
        1,
        null,
        [],
        [],
        IdentityState: "active",
        RiskTier: tier,
        Budgets: budgets);

    /// <summary>The chat model, allowed at its test version.</summary>
    public static AllowedModel ChatModel { get; } = new(LlmGatewayFactory.ChatModel, "vendor-chat-large", [LlmGatewayFactory.ChatVersion], 30, ["claims", "member-contact"]);

    /// <summary>The embeddings model.</summary>
    public static AllowedModel EmbedModel { get; } = new(LlmGatewayFactory.EmbedModel, "vendor-embed", ["1"], 0, ["claims"]);

    /// <summary>
    /// A chat request body.
    /// </summary>
    /// <param name="model">Model.</param>
    /// <param name="content">User message.</param>
    /// <returns>The body.</returns>
    public static JsonObject Chat(string model = LlmGatewayFactory.ChatModel, string content = "Summarise claim C-1.") => new()
    {
        ["model"] = model,
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = "You summarise claims." },
            new JsonObject { ["role"] = "user", ["content"] = content }),
    };

    /// <summary>
    /// Sends a call with a bearer credential and an optional subject token.
    /// </summary>
    /// <param name="client">Client.</param>
    /// <param name="path">Path.</param>
    /// <param name="credential">Bearer credential.</param>
    /// <param name="body">Body, or <c>null</c> for GET.</param>
    /// <param name="subject">Subject token.</param>
    /// <returns>The response.</returns>
    public static Task<HttpResponseMessage> SendAsync(this HttpClient client, string path, string? credential, JsonNode? body = null, string? subject = null)
    {
        var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (credential is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        if (subject is not null) request.Headers.Add("X-Subject-Token", subject);
        return client.SendAsync(request);
    }

    /// <summary>
    /// Reads a stream: the text, the finish reason, the usage total and any error code.
    /// </summary>
    /// <param name="events">Server-sent events.</param>
    /// <returns>What the agent received.</returns>
    public static (string Text, string? Finish, int? Usage, string? Error) ReadStream(string events)
    {
        var text = new System.Text.StringBuilder();
        string? finish = null, error = null;
        int? usage = null;
        foreach (var chunk in StreamChunks(events))
        {
            if (chunk["error"] is { } e) error = e["code"]!.GetValue<string>();
            if (chunk["usage"] is { } u) usage = u["total_tokens"]!.GetValue<int>();
            foreach (var choice in chunk["choices"]?.AsArray() ?? [])
            {
                text.Append(choice!["delta"]?["content"]?.GetValue<string>());
                finish ??= choice["finish_reason"]?.GetValue<string>();
            }
        }

        return (text.ToString(), finish, usage, error);
    }

    /// <summary>
    /// Reads a stream's chunks, up to <c>[DONE]</c>.
    /// </summary>
    /// <param name="events">Server-sent events.</param>
    /// <returns>The chunks.</returns>
    public static IEnumerable<JsonNode> StreamChunks(string events) =>
        events.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => l[6..]).TakeWhile(l => l != "[DONE]").Select(l => JsonNode.Parse(l)!);

    /// <summary>
    /// Reads a JSON body.
    /// </summary>
    /// <param name="response">Response.</param>
    /// <returns>The body.</returns>
    public static async Task<JsonNode> JsonAsync(this HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    /// <summary>
    /// Waits for an audit event.
    /// </summary>
    /// <param name="factory">Gateway.</param>
    /// <param name="match">Condition.</param>
    /// <returns>The event.</returns>
    public static async Task<AuditEvent> AuditEventAsync(this LlmGatewayFactory factory, Func<AuditEvent, bool> match)
    {
        for (var i = 0; i < 200; i++)
        {
            if (factory.Audit.Delivered.LastOrDefault(e => e.EventType == AuditEventTypes.LlmRequest && match(e)) is { } found) return found;
            await Task.Delay(20);
        }

        throw new Xunit.Sdk.XunitException("No matching llm.request audit event.");
    }
}
