using System.Text.Json;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Gateway.IntegrationTests;

/// <summary>
/// Interoperability with the official MCP C# SDK client (MG-F03, MG-A02): an unmodified SDK client, configured only
/// with the gateway URL and the two token headers, can discover and call tools in every supported protocol revision,
/// stateless (2026-07-28, its default) or session-based.
/// </summary>
public sealed class SdkConformanceTests : GatewayTestBase
{
    /// <summary>The SDK client connects in the requested revision (the newest by default), lists and calls tools.</summary>
    /// <param name="protocolVersion">Requested revision, or <c>null</c> for the SDK's default.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    public async Task SdkClient_ListsAndCallsTools(string? protocolVersion)
    {
        await using var client = await ConnectAsync(new McpClientOptions { ProtocolVersion = protocolVersion });
        var tools = await client.ListToolsAsync();
        var result = await client.CallToolAsync("claims_lookup", new Dictionary<string, object?> { ["claimId"] = "C777" });

        Assert.Equal(protocolVersion ?? "2026-07-28", client.NegotiatedProtocolVersion);
        Assert.Equal(["claims_lookup"], tools.Select(t => t.Name));
        Assert.Contains("Claim C777", string.Join(" ", result.Content.Select(c => c.ToString())));
    }

    /// <summary>
    /// The SDK client answers a backend's elicitation through the gateway: the interim result, the user's answer and the
    /// retry with the gateway-sealed state all work with an unmodified client.
    /// </summary>
    [Fact]
    public async Task SdkClient_AnswersElicitation()
    {
        Backend.InputRequired = request => request.InputResponses is not null
            ? null
            : JsonSerializer.Deserialize<InputRequiredResult>(
                """{"resultType":"input_required","inputRequests":{"confirm":{"method":"elicitation/create","params":{"mode":"form","message":"Confirm the lookup?","requestedSchema":{"type":"object","properties":{"ok":{"type":"boolean"}}}}}},"requestState":"srv"}""",
                McpJsonUtilities.DefaultOptions);
        var asked = 0;
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers
            {
                ElicitationHandler = (_, _) =>
                {
                    Interlocked.Increment(ref asked);
                    return ValueTask.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["ok"] = JsonDocument.Parse("true").RootElement.Clone() } });
                },
            },
        };

        await using var client = await ConnectAsync(options);
        await client.ListToolsAsync(); // the tool definition tells the client which arguments it must mirror into headers
        var result = await client.CallToolAsync("claims_lookup", new Dictionary<string, object?> { ["claimId"] = "C778" });

        Assert.Equal(1, asked);
        Assert.Contains("Claim C778", string.Join(" ", result.Content.Select(c => c.ToString())));
        Assert.Equal("srv", Assert.Single(Backend.Retries).RequestState);
    }

    /// <summary>The SDK client lists and uses granted prompts and resources through the gateway, in both eras.</summary>
    /// <param name="protocolVersion">Requested revision, or <c>null</c> for the SDK's default (2026-07-28).</param>
    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    public async Task SdkClient_UsesPromptsAndResources(string? protocolVersion)
    {
        var policy = TestPolicies.ClaimsAgent(AgentPrincipal);
        Gateway.Policies.Set(policy with { Grants = [.. policy.Grants, TestPolicies.Grant(TestCatalog.SummarizeClaim), TestPolicies.Grant(TestCatalog.ClaimRecord)] });

        await using var client = await ConnectAsync(new McpClientOptions { ProtocolVersion = protocolVersion });
        var prompts = await client.ListPromptsAsync();
        var prompt = await client.GetPromptAsync("summarize_claim", new Dictionary<string, object?> { ["claimId"] = "C42" });
        var templates = await client.ListResourceTemplatesAsync();
        var read = await client.ReadResourceAsync("claims://claims/C42");

        Assert.Equal(["summarize_claim"], prompts.Select(p => p.Name));
        Assert.Contains("Summarize claim C42", string.Join(" ", prompt.Messages.Select(m => m.Content.ToString())));
        Assert.Equal(["claims://claims/{claimId}"], templates.Select(t => t.UriTemplate));
        Assert.Contains("status paid", ((TextResourceContents)Assert.Single(read.Contents)).Text);
    }

    /// <summary>
    /// Connects an SDK client to the gateway with the agent and subject tokens.
    /// </summary>
    private Task<McpClient> ConnectAsync(McpClientOptions options)
    {
        var http = Gateway.CreateClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {Gateway.AgentIssuer.Token(AgentPrincipal)}",
                    ["X-Subject-Token"] = Gateway.SubjectToken(TestPolicies.Persona),
                },
            },
            http);
        return McpClient.CreateAsync(transport, options);
    }
}
