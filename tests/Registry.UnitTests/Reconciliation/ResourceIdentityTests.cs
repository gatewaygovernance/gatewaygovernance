using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Extensions.Options;
using Registry.Domain.Agents;
using Registry.Infrastructure.Reconciliation;

namespace Registry.UnitTests.Reconciliation;

/// <summary>
/// The identity boundary on the cloud side (ADR-0024): agent identities read from Azure Resource Graph must sit in the
/// boundary group of their registered environment, name a template, and carry the registry's governance tags.
/// </summary>
public sealed class ResourceIdentityTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid AgentId = Guid.NewGuid();
    private static readonly Guid Sponsor = Guid.NewGuid();

    private static readonly IReadOnlyList<AgentSnapshot> Agents =
    [
        new(AgentId, "claims-assistant", LifecycleState.Active, ["oid-dev"],
            [new IdentitySnapshot("dev", "oid-dev", [$"mcp-registry-id:{AgentId}", "mcp-environment:dev", "mcp-class:application", $"mcp-sponsor:{Sponsor}", "zone:east"], true)]),
    ];

    /// <summary>An identity exactly as the template creates it reports nothing; directory-only boundary tags are not expected on the resource.</summary>
    [Fact]
    public void TemplatedIdentities_HaveNoDrift()
    {
        Assert.Empty(Reconciler.Compare(Agents, null, [], [], Now, [Identity()]));
    }

    /// <summary>Every way an identity can leave the template path is drift, and one in another environment's group suspends it.</summary>
    [Fact]
    public void HandCraftedIdentities_AreDrift()
    {
        var tags = Tags();
        tags.Remove("mcp-template");
        var drifts = Reconciler.Compare(
            Agents, null, [], [], Now,
            [
                Identity(group: "rg-team-sandbox", name: "id-agent-claims-assistant-copy", principal: "oid-shadow"),
                Identity(name: "id-agent-untemplated", tags: tags, principal: "oid-untemplated"),
                Identity(group: "rg-agent-identities-prod", name: "id-agent-claims-assistant-moved"),
            ]);

        Assert.Contains(drifts, d => d.Kind == "identity-outside-boundary" && d.Subject == "id-agent-claims-assistant-copy");
        Assert.Contains(drifts, d => d.Kind == "unregistered-identity" && d.Subject == "id-agent-claims-assistant-copy");
        Assert.Contains(drifts, d => d.Kind == "untemplated-identity" && d.Subject == "id-agent-untemplated");
        var moved = Assert.Single(drifts, d => d.Kind == "boundary-mismatch");
        Assert.Equal((AgentId, "dev", "claims-assistant"), (moved.AgentId, moved.Environment, moved.Subject));
    }

    /// <summary>A resource tag that contradicts the registry is a boundary mismatch; a missing one is untagged.</summary>
    [Fact]
    public void ResourceTags_AreCheckedAgainstTheRegistry()
    {
        var tags = Tags();
        tags["mcp-class"] = "enterprise";
        tags.Remove("mcp-sponsor");

        var drifts = Reconciler.Compare(Agents, null, [], [], Now, [Identity(tags: tags)]);

        Assert.Contains(drifts, d => d.Kind == "boundary-mismatch" && d.Detail.Contains("mcp-class:application (directory has mcp-class:enterprise)", StringComparison.Ordinal));
        Assert.Contains(drifts, d => d.Kind == "untagged-principal" && d.Detail.Contains("mcp-sponsor", StringComparison.Ordinal));
    }

    /// <summary>The Resource Graph source queries with the registry's token, follows the skip token, and reads each row.</summary>
    [Fact]
    public async Task ResourceGraph_IsPagedAndParsed()
    {
        var handler = new ResourceGraph();
        var source = new ResourceGraphIdentitySource(
            new HttpClient(handler), new StaticToken(), Options.Create(new ReconciliationOptions { ResourceSubscriptions = ["sub-1"] }));

        var identities = await source.ListAgentIdentitiesAsync(CancellationToken.None);

        Assert.Equal(["id-agent-a-dev", "id-agent-b-dev"], identities.Select(i => i.Name));
        Assert.Equal(("rg-agent-identities-dev", "oid-a", "application"), (identities[0].ResourceGroup, identities[0].PrincipalId, identities[0].Tags["mcp-class"]));
        Assert.Empty(identities[1].Tags);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.All(handler.Authorizations, a => Assert.Equal("Bearer arm-token", a));
        Assert.Equal("sub-1", handler.Bodies[0]["subscriptions"]![0]!.GetValue<string>());
        Assert.Contains("microsoft.managedidentity/userassignedidentities", handler.Bodies[0]["query"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("page-2", handler.Bodies[1]["options"]!["$skipToken"]!.GetValue<string>());
    }

    private static Dictionary<string, string> Tags() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["mcp-registry-id"] = AgentId.ToString(),
        ["mcp-environment"] = "dev",
        ["mcp-class"] = "application",
        ["mcp-sponsor"] = Sponsor.ToString(),
        ["mcp-template"] = "application-agent@1",
    };

    private static ResourceIdentity Identity(string group = "rg-agent-identities-dev", string name = "id-agent-claims-assistant-dev", string principal = "oid-dev", Dictionary<string, string>? tags = null) =>
        new($"/subscriptions/s/resourceGroups/{group}/providers/Microsoft.ManagedIdentity/userAssignedIdentities/{name}", name, group, principal, tags ?? Tags());

    /// <summary>A token for any scope.</summary>
    private sealed class StaticToken : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("arm-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>Two pages of Resource Graph results.</summary>
    private sealed class ResourceGraph : HttpMessageHandler
    {
        public List<JsonNode> Bodies { get; } = [];

        public List<string> Authorizations { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            Authorizations.Add(request.Headers.Authorization!.ToString());
            var page = Bodies.Count == 1
                ? """{"data":[{"id":"/x/a","name":"id-agent-a-dev","resourceGroup":"rg-agent-identities-dev","principalId":"oid-a","tags":{"mcp-class":"application"}}],"$skipToken":"page-2"}"""
                : """{"data":[{"id":"/x/b","name":"id-agent-b-dev","resourceGroup":"rg-agent-identities-dev","principalId":"oid-b","tags":null}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "application/json") };
        }
    }
}
