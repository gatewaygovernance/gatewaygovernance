using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using ModelContextProtocol.Client;

namespace Gateway.IntegrationTests;

/// <summary>
/// Client-side-only migration (MG-A02, plan item 7.1, <c>docs/migration/playbook.md</c>): the same agent code works
/// against the MCP server directly and through the gateway, with only the endpoint changed and the
/// <c>X-Subject-Token</c> header added. Covered for the official SDK client and for a hand-rolled JSON-RPC client.
/// </summary>
public sealed class MigrationTests : GatewayTestBase
{
    private const string BackendBase = "https://claims-mcp.test";

    /// <summary>An SDK-based agent gets the same tool result before and after migration.</summary>
    [Fact]
    public async Task SdkClient_MigratesWithEndpointAndHeaderOnly()
    {
        var actorToken = Gateway.AgentIssuer.Token(AgentPrincipal);

        var direct = await SdkAgentAsync(
            new HttpClient(Backend.CreateHandler()) { BaseAddress = new Uri(BackendBase) },
            new Uri($"{BackendBase}/mcp"),
            new() { ["Authorization"] = $"Bearer {actorToken}" });

        var gatewayHttp = Gateway.CreateClient();
        var migrated = await SdkAgentAsync(
            gatewayHttp,
            new Uri(gatewayHttp.BaseAddress!, "/mcp"),
            new() { ["Authorization"] = $"Bearer {actorToken}", ["X-Subject-Token"] = SubjectToken() });

        Assert.Equal(direct, migrated);
    }

    /// <summary>A hand-rolled JSON-RPC agent gets the same tool result before and after migration.</summary>
    [Fact]
    public async Task RawJsonRpcClient_MigratesWithEndpointAndHeaderOnly()
    {
        var actorToken = Gateway.AgentIssuer.Token(AgentPrincipal);

        var direct = await RawAgentAsync(new McpTestClient(new HttpClient(Backend.CreateHandler()) { BaseAddress = new Uri(BackendBase) }, actorToken, null));
        var migrated = await RawAgentAsync(new McpTestClient(Gateway.CreateClient(), actorToken, SubjectToken()));

        Assert.Equal(direct, migrated);
    }

    /// <summary>
    /// The agent's unchanged business logic on the SDK: connect, discover, call.
    /// </summary>
    /// <param name="http">HTTP client.</param>
    /// <param name="endpoint">MCP endpoint (the only configuration that changes).</param>
    /// <param name="headers">Request headers (the subject token is the only addition).</param>
    /// <returns>The tool result text.</returns>
    private static async Task<string> SdkAgentAsync(HttpClient http, Uri endpoint, Dictionary<string, string> headers)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp, AdditionalHeaders = headers },
            http);
        await using var client = await McpClient.CreateAsync(transport);

        var tools = await client.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "claims_lookup");
        var result = await client.CallToolAsync("claims_lookup", new Dictionary<string, object?> { ["claimId"] = "C900" });
        return string.Join(" ", result.Content.Select(c => c.ToString()));
    }

    /// <summary>
    /// The agent's unchanged business logic on raw JSON-RPC: initialize, discover, call.
    /// </summary>
    /// <param name="client">Client bound to the endpoint and headers.</param>
    /// <returns>The tool result content.</returns>
    private static async Task<string> RawAgentAsync(McpTestClient client)
    {
        await client.InitializeAsync();

        var tools = await client.ListToolsAsync();
        Assert.Contains(tools.Result!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "claims_lookup");
        var result = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C900" });
        Assert.Null(result.Body?["error"]);
        return result.Result!["content"]!.ToJsonString();
    }

    /// <summary>
    /// The human's token, as the agent already holds it for the user it acts for.
    /// </summary>
    private string SubjectToken() =>
        Gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona });
}
