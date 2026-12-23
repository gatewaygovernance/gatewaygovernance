using System.Net;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Policy;

namespace Gateway.IntegrationTests;

/// <summary>
/// persona-assurance: the person an agent acts for must authenticate through the persona's identity provider, at or above the
/// persona's assurance levels from the policy.
/// </summary>
public sealed class PersonaAssuranceTests : GatewayTestBase
{
    /// <summary>A subject without MFA is refused for a persona that requires AAL2, and accepted with it.</summary>
    [Fact]
    public async Task SubjectBelowPersonaAal_IsRefused()
    {
        Gateway.Policies.Set(Policy("spn-assurance-aal", new PolicyPersonaDto(TestPolicies.Persona, null, 2, null)));

        var weak = await Client("spn-assurance-aal", mfa: false).InitializeAsync();
        var strong = await Client("spn-assurance-aal", mfa: true).InitializeAsync();

        Assert.Equal(HttpStatusCode.Forbidden, weak.Status);
        Assert.Equal("assurance_insufficient", weak.Reason);
        Assert.Equal(HttpStatusCode.OK, strong.Status);
    }

    /// <summary>An external persona's IAL requirement is not met by MFA alone.</summary>
    [Fact]
    public async Task SubjectBelowPersonaIal_IsRefused()
    {
        Gateway.Policies.Set(Policy("spn-assurance-ial", new PolicyPersonaDto(TestPolicies.Persona, null, 2, 2)));

        var reply = await Client("spn-assurance-ial", mfa: true).InitializeAsync();

        Assert.Equal("assurance_insufficient", reply.Reason);
    }

    /// <summary>A persona bound to another identity provider cannot be asserted by this one.</summary>
    [Fact]
    public async Task PersonaFromAnotherProvider_IsRefused()
    {
        Gateway.Policies.Set(Policy("spn-assurance-idp", new PolicyPersonaDto(TestPolicies.Persona, "partner-idp", 1, null)));

        var reply = await Client("spn-assurance-idp", mfa: true).InitializeAsync();

        Assert.Equal("persona_provider_mismatch", reply.Reason);
    }

    /// <summary>
    /// A claims agent whose policy states the persona requirement.
    /// </summary>
    private static EffectivePolicyDto Policy(string principal, PolicyPersonaDto persona) =>
        TestPolicies.ClaimsAgent(principal) with { Personas = [persona] };

    /// <summary>
    /// A client acting for a human whose token proves MFA or not.
    /// </summary>
    private McpTestClient Client(string principal, bool mfa)
    {
        var claims = new Dictionary<string, object> { ["persona"] = TestPolicies.Persona };
        if (mfa) claims["amr"] = new[] { "pwd", "mfa" };
        return new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(principal), Gateway.HumanIssuer.Token("human-1", claims: claims));
    }
}
