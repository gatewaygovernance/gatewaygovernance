using System.Net;
using System.Text.Json.Nodes;
using McpServer.Sdk.Tests.Infrastructure;
using ModelContextProtocol.Client;
using Platform.Audit;
using Platform.Audit.Transports;
using Platform.Policy;

namespace McpServer.Sdk.Tests;

/// <summary>
/// MS-F05 and GR-07 through the reference connector: governed prompts and resources are listed, served, refused and
/// audited like tools, and identifiers leave only for a caller holding the re-identification scope.
/// </summary>
public sealed class ContextTests : IDisposable
{
    private const string Reidentify = "claims.phi.read";

    private readonly ReferenceConnector _connector = new();

    /// <summary>A granted persona lists, gets and reads the governed prompt and resources, each audited.</summary>
    [Fact]
    public async Task PromptsAndResources_AreServedAndAudited()
    {
        var policy = _connector.GrantBoth();
        await using var client = await _connector.ConnectAsync(ReferenceConnector.Member);

        Assert.Equal(["explain_claim_status"], (await client.ListPromptsAsync()).Select(p => p.Name));
        Assert.Equal(["claim_status_codes"], (await client.ListResourcesAsync()).Select(r => r.Name));
        Assert.Equal(["claim_status_code"], (await client.ListResourceTemplatesAsync()).Select(r => r.Name));

        var prompt = await client.GetPromptAsync("explain_claim_status", new Dictionary<string, object?> { ["status"] = "denied" });
        Assert.Contains("not paid", JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(prompt.Messages))!.ToJsonString(), StringComparison.Ordinal);
        var one = await client.ReadResourceAsync("claims://reference/status-codes/paid");
        Assert.Contains("adjudicated and paid", System.Text.Json.JsonSerializer.Serialize(one.Contents), StringComparison.Ordinal);
        await client.ReadResourceAsync("claims://reference/status-codes");

        var audit = await _connector.AuditEventAsync(e => e.Method == "prompts/get" && e.Decision == AuditDecisions.Allow);
        Assert.Equal(("explain_claim_status", policy.AgentId), (audit.Tool, audit.AgentId));
        Assert.Equal(["claims"], audit.DataClasses);
        var read = await _connector.AuditEventAsync(e => e.Method == "resources/read" && e.Tool == "claim_status_code");
        Assert.Equal(AuditDecisions.Allow, read.Decision);
        Assert.DoesNotContain(_connector.Audit, e => System.Text.Json.JsonSerializer.Serialize(e, AuditJson.Options).Contains("reference/status-codes/paid", StringComparison.Ordinal));
    }

    /// <summary>A persona without the grant sees nothing and is refused; an unknown URI is refused before connector code.</summary>
    [Fact]
    public async Task UngrantedContext_IsHiddenAndRefused()
    {
        var policy = _connector.GrantBoth();
        _connector.Registry.Register(policy with { Grants = [.. policy.Grants.Where(g => g.Kind == CapabilityKinds.Tool)] });
        await using var client = await _connector.ConnectAsync(ReferenceConnector.Member);

        Assert.Empty(await client.ListPromptsAsync());
        Assert.Empty(await client.ListResourceTemplatesAsync());

        var headers = Headers(_connector.PersonToken(ReferenceConnector.Member));
        var (status, body, _) = await _connector.SendAsync("prompts/get", new JsonObject { ["name"] = "explain_claim_status", ["arguments"] = new JsonObject { ["status"] = "paid" } }, headers);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("not_granted", body!["error"]!["data"]!["reason"]!.GetValue<string>());

        (status, body, _) = await _connector.SendAsync("resources/read", new JsonObject { ["uri"] = "claims://members/W123" }, headers);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("tool_unknown", body!["error"]!["data"]!["reason"]!.GetValue<string>());
        Assert.DoesNotContain("W123", body.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>A token without a resource's scope cannot read it.</summary>
    [Fact]
    public async Task ContextScopes_AreRequired()
    {
        _connector.GrantBoth();
        var (status, body, _) = await _connector.SendAsync(
            "resources/read", new JsonObject { ["uri"] = "claims://reference/status-codes" }, Headers(_connector.PersonToken(ReferenceConnector.Member, ["other.read"])));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("scope_insufficient", body!["error"]!["data"]!["reason"]!.GetValue<string>());
    }

    /// <summary>The member's name leaves only with the re-identification scope, and the audit says which data left (GR-07).</summary>
    [Fact]
    public async Task Identifiers_LeaveOnlyWhenReidentified()
    {
        _connector.GrantBoth();
        async Task<string> CallAsync(IEnumerable<string>? scopes)
        {
            await using var client = await _connector.ConnectAsync(ReferenceConnector.Staff, _connector.PersonToken(ReferenceConnector.Staff, scopes));
            var result = await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });
            return result.StructuredContent!.Value.GetRawText();
        }

        Assert.DoesNotContain("Pat Member", await CallAsync(null), StringComparison.Ordinal);
        var deidentified = await _connector.AuditEventAsync(e => e.Decision == AuditDecisions.Allow && e.Persona == ReferenceConnector.Staff);
        Assert.Equal(["claims"], deidentified.ObservedDataClasses);

        Assert.Contains("Pat Member", await CallAsync([.. _connector.CapabilityScopes, Reidentify]), StringComparison.Ordinal);
        var reidentified = await _connector.AuditEventAsync(e => e.Decision == AuditDecisions.Allow && e.ObservedDataClasses.Contains("demographics"));
        Assert.Equal(ReferenceConnector.Staff, reidentified.Persona);
    }

    /// <inheritdoc />
    public void Dispose() => _connector.Dispose();

    private static Dictionary<string, string> Headers(string token) =>
        new() { ["Authorization"] = $"Bearer {token}", ["X-Agent-Principal"] = ReferenceConnector.AgentPrincipal };
}
