using System.Net;
using Gateway.TestSupport;
using LlmGateway.IntegrationTests.Infrastructure;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// ADR-0012: with a second provider trusted for agents, a workload token reaches an agent's policy and allowlist only
/// when it comes from the provider that vouches for the agent's principal.
/// </summary>
public sealed class ProviderBindingTests : IDisposable
{
    private readonly TestIssuer _partner = new("https://partner-agents.test", TestDefaults.AgentClaims);
    private readonly LlmGatewayFactory _gateway = new(new Dictionary<string, string?>
    {
        ["IdentityProviders:2:Id"] = "partner-agents",
        ["IdentityProviders:2:Type"] = "oidc",
        ["IdentityProviders:2:Issuer"] = "https://partner-agents.test",
        ["IdentityProviders:2:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:2:Roles:0"] = "Actor",
        ["IdentityProviders:2:RequiredScopes:0"] = TestDefaults.AgentScope,
    });

    /// <summary>A token from the other agent provider with the registered principal gets neither completions nor the model list.</summary>
    [Fact]
    public async Task OtherActorProvider_WithARegisteredPrincipal_IsRefused()
    {
        _partner.Publish(_gateway.IdpMetadata);
        _gateway.Registry.Register(LlmTestAgents.Agent("spn-bound") with { IdentityProvider = "agents" }, [LlmTestAgents.ChatModel]);
        var client = _gateway.CreateClient();

        var forged = await client.SendAsync("/v1/chat/completions", _partner.Token("spn-bound"), LlmTestAgents.Chat());
        var models = await client.SendAsync("/v1/models", _partner.Token("spn-bound"));
        var genuine = await client.SendAsync("/v1/chat/completions", _gateway.AgentIssuer.Token("spn-bound"), LlmTestAgents.Chat());

        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (forged.StatusCode, (await forged.JsonAsync())["error"]!["code"]!.GetValue<string>()));
        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (models.StatusCode, (await models.JsonAsync())["error"]!["code"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.OK, genuine.StatusCode);
        Assert.Single(_gateway.Models.Received);
    }

    /// <summary>With two providers trusted for agents, a policy that records no provider binds to neither.</summary>
    [Fact]
    public async Task PolicyWithoutProvider_WithTwoActorProviders_IsRefused()
    {
        _partner.Publish(_gateway.IdpMetadata);
        _gateway.Registry.Register(LlmTestAgents.Agent("spn-unbound"), [LlmTestAgents.ChatModel]);

        var response = await _gateway.CreateClient().SendAsync("/v1/chat/completions", _gateway.AgentIssuer.Token("spn-unbound"), LlmTestAgents.Chat());

        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (response.StatusCode, (await response.JsonAsync())["error"]!["code"]!.GetValue<string>()));
        Assert.Empty(_gateway.Models.Received);
    }

    /// <inheritdoc />
    public void Dispose() => _gateway.Dispose();
}
