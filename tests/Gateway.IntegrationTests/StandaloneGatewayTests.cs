using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Policy.Client.Files;

namespace Gateway.IntegrationTests;

/// <summary>
/// A gateway deployed without the AI Registry (ADR-0011 decision 4): policy comes from a static file named by
/// <c>Integrations:Policy: file</c>, calls are enforced exactly as with the registry, and the controls report states
/// the standalone policy source.
/// </summary>
public sealed class StandaloneGatewayTests : GatewayTestBase, IDisposable
{
    private readonly string _file = WritePolicyFile();

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Integrations:Policy"] = "file",
        ["Integrations:PolicyFile"] = _file,
        ["Registry:BaseUrl"] = null,
    };

    /// <summary>A granted tool is served from the file's catalog; an ungranted one is refused.</summary>
    [Fact]
    public async Task FilePolicy_IsEnforced()
    {
        var client = await InitializedAgentAsync();

        var granted = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C12345678" });
        var ungranted = await client.CallToolAsync("member_profile", new JsonObject { ["memberId"] = "M1" });

        Assert.Equal(HttpStatusCode.OK, granted.Status);
        Assert.Contains("Claim C12345678", granted.Result!["content"]![0]!["text"]!.ToString());
        Assert.Equal("tool_unknown", ungranted.Reason);
    }

    /// <summary>The controls report names the policy source, so evidence shows the deployment was ungoverned.</summary>
    [Fact]
    public async Task Report_NamesFilePolicySource()
    {
        var report = JsonNode.Parse(await (await Gateway.Admin().GetAsync("/admin/v1/controls")).Content.ReadAsStringAsync())!;

        Assert.Equal("file", report["integrations"]!["policy"]!.GetValue<string>());
    }

    /// <inheritdoc />
    public void Dispose() => File.Delete(_file);

    /// <summary>
    /// Writes the default test agent's grant and catalog as a policy file (JSON is valid YAML).
    /// </summary>
    private static string WritePolicyFile()
    {
        var policy = TestPolicies.ClaimsAgent(AgentPrincipal);
        var document = new PolicyFileDocument(
            policy.Servers,
            policy.Compliance,
            [new PolicyFileAgent(policy.ExternalKey, policy.AgentName, AgentPrincipal, policy.Environment, null, null, null, policy.AgentCallsPerMinute, policy.Grants, null)]);
        var path = Path.Combine(Path.GetTempPath(), $"policy-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(document, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return path;
    }
}
