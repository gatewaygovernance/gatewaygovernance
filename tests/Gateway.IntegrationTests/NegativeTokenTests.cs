using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.IntegrationTests.RedTeam;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// Negative identity suite (plan item 3.9, IA-2): every attack is refused with a structured 401 (403 for a token
/// lacking the required scope), while legitimate key rollover and bounded clock skew keep working.
/// </summary>
public sealed class NegativeTokenTests : GatewayTestBase
{
    /// <summary>Unsigned (<c>alg: none</c>) and algorithm-confusion (HS256 keyed with the RSA public key) tokens are refused.</summary>
    /// <param name="kind">Attack.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("confusion")]
    [Trait(RedTeamScenarios.Category, RedTeamScenarios.Value)]
    [Trait(RedTeamScenarios.Scenario, RedTeamScenarios.TokenForgery)]
    public async Task AlgorithmAttacks_AreRejected(string kind)
    {
        var issuer = Gateway.AgentIssuer;
        var token = kind == "none" ? issuer.UnsignedToken(AgentPrincipal) : issuer.AlgorithmConfusionToken(AgentPrincipal);

        var reply = await new McpTestClient(Gateway.CreateClient(), token, HumanToken()).InitializeAsync();

        Assert.Equal((HttpStatusCode.Unauthorized, "token_invalid"), (reply.Status, reply.Reason));
    }

    /// <summary>An agent token presented as the human token is refused: the agent issuer is not trusted for subjects.</summary>
    [Fact]
    public async Task ActorToken_AsSubject_IsUntrusted()
    {
        var agentToken = Gateway.AgentIssuer.Token(AgentPrincipal);

        var reply = await new McpTestClient(Gateway.CreateClient(), agentToken, Gateway.AgentIssuer.Token("someone-else")).InitializeAsync();

        Assert.Equal("issuer_not_trusted", reply.Reason);
    }

    /// <summary>
    /// A valid agent token without the scope its issuer must grant is refused on every call with a structured 403 and an
    /// RFC 6750 <c>insufficient_scope</c> challenge (token-scopes); a token with the scope among others is accepted.
    /// </summary>
    /// <param name="roles">Application roles on the token.</param>
    /// <param name="accepted">Expected outcome.</param>
    [Theory]
    [InlineData("Other.Role", false)]
    [InlineData("mcp.invoke", false)]
    [InlineData("Other.Role Mcp.Invoke", true)]
    [Trait(RedTeamScenarios.Category, RedTeamScenarios.Value)]
    [Trait(RedTeamScenarios.Scenario, RedTeamScenarios.ScopeEscalation)]
    public async Task ActorToken_WithoutRequiredScope_IsForbidden(string roles, bool accepted)
    {
        var token = Gateway.AgentIssuer.Token(AgentPrincipal, claims: new Dictionary<string, object> { ["roles"] = roles.Split(' ') });

        var reply = await new McpTestClient(Gateway.CreateClient(), token, HumanToken()).InitializeAsync();

        if (accepted)
        {
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return;
        }

        Assert.Equal((HttpStatusCode.Forbidden, "scope_insufficient"), (reply.Status, reply.Reason));
        Assert.StartsWith("Bearer error=\"insufficient_scope\"", reply.Headers.WwwAuthenticate.ToString());
    }

    /// <summary>A valid human token carrying a health identifier in a claim is refused, naming the claim but not its value (token-claim-screening).</summary>
    [Fact]
    public async Task SubjectToken_WithSensitiveClaim_IsForbidden()
    {
        var human = Gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona, ["member_id"] = "M12345678" });

        var reply = await new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), human).InitializeAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "token_claims_sensitive"), (reply.Status, reply.Reason));
        Assert.DoesNotContain("M12345678", reply.Body!.ToJsonString());
    }

    /// <summary>After the IdP rolls its signing key, tokens with the new key id validate (JWKS refreshed on unknown kid).</summary>
    [Fact]
    public async Task KeyRollover_NewKeyIsAccepted()
    {
        Assert.Equal(HttpStatusCode.OK, (await Gateway.Agent(AgentPrincipal).InitializeAsync()).Status);

        Gateway.AgentIssuer.RotateKey(Gateway.IdpMetadata);
        var reply = await Gateway.Agent(AgentPrincipal).InitializeAsync();

        Assert.Equal(HttpStatusCode.OK, reply.Status);
    }

    /// <summary>Expiry within the allowed skew (60 s) is tolerated; beyond it the token is refused.</summary>
    /// <param name="expiredSecondsAgo">How long ago the token expired.</param>
    /// <param name="accepted">Expected outcome.</param>
    [Theory]
    [InlineData(30, true)]
    [InlineData(120, false)]
    public async Task ClockSkew_IsBounded(int expiredSecondsAgo, bool accepted)
    {
        var token = Gateway.AgentIssuer.Token(AgentPrincipal, lifetime: TimeSpan.FromSeconds(-expiredSecondsAgo));

        var reply = await new McpTestClient(Gateway.CreateClient(), token, HumanToken()).InitializeAsync();

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, reply.Status);
    }

    /// <summary>A SAML assertion works for the agent that first presented it; another agent replaying it is refused.</summary>
    [Fact]
    public async Task SamlAssertion_ReplayedByAnotherAgent_IsRejected()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-other-agent"));
        var assertion = Gateway.SamlIssuer.Assertion("member-7", attributes: new Dictionary<string, string> { ["persona"] = TestPolicies.Persona });
        var owner = new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), assertion);
        await owner.InitializeAsync();

        var ownerCall = await owner.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });
        var replay = await new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token("spn-other-agent"), assertion).InitializeAsync();

        Assert.Equal(HttpStatusCode.OK, ownerCall.Status);
        Assert.Equal((HttpStatusCode.Unauthorized, "token_replayed"), (replay.Status, replay.Reason));
    }

    /// <summary>A <c>OneTimeUse</c> assertion is accepted for exactly one request.</summary>
    [Fact]
    public async Task SamlOneTimeUseAssertion_SecondUse_IsRejected()
    {
        var assertion = Gateway.SamlIssuer.Assertion("member-7", oneTimeUse: true);
        var client = new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), assertion);

        var first = await client.InitializeAsync();
        var second = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal("token_replayed", second.Reason);
    }

    /// <summary>
    /// A valid human token.
    /// </summary>
    private string HumanToken() => Gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona });
}
