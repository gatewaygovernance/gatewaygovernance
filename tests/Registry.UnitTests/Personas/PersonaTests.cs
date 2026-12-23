using Registry.Domain.Agents;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Personas;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Personas;

/// <summary>
/// ADR-0012 slice 1: personas are validated records, grants are checked against them (usable, regulated reach,
/// assurance), and per-environment identities keep their own state.
/// </summary>
public sealed class PersonaTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>A persona may list only regulated categories, and its levels must be 1–3.</summary>
    [Fact]
    public void Define_IsValidated()
    {
        Assertions.ViolatesRule("persona.category_not_regulated", () => Persona.Define(Definition(categories: ["formulary"]), _fixture.Compliance, _fixture.Now));
        Assertions.ViolatesRule("validation.aal_out_of_range", () => Persona.Define(Definition(assurance: new AssuranceLevels(2, 4, 2)), _fixture.Compliance, _fixture.Now));
        Assertions.ViolatesRule("validation.id_invalid", () => Persona.Define(Definition(id: "Pharmacy User"), _fixture.Compliance, _fixture.Now));
    }

    /// <summary>A reserved persona, or one past its review grace, is not usable.</summary>
    [Fact]
    public void Usability_FollowsStatusAndReview()
    {
        Assert.True(Persona.Define(Definition(reviewBy: DateOnly.FromDateTime(_fixture.Now.UtcDateTime)), _fixture.Compliance, _fixture.Now).IsUsableAt(_fixture.Now.AddDays(Persona.ReviewGraceDays)));
        Assert.False(Persona.Define(Definition(reviewBy: DateOnly.FromDateTime(_fixture.Now.UtcDateTime)), _fixture.Compliance, _fixture.Now).IsUsableAt(_fixture.Now.AddDays(Persona.ReviewGraceDays + 1)));
        Assert.False(Persona.Define(Definition(status: PersonaStatus.Reserved), _fixture.Compliance, _fixture.Now).IsUsableAt(_fixture.Now));
    }

    /// <summary>Grants are refused for unknown, unusable or out-of-reach personas.</summary>
    [Fact]
    public void Grants_AreCheckedAgainstPersonas()
    {
        var server = _fixture.Server();
        GrantReferences With(Persona persona) => new(new Dictionary<string, Domain.Catalog.McpServer> { [server.Key] = server }, new Dictionary<string, Persona> { [persona.Id] = persona });
        var phiGrant = _fixture.Terms().Grants;

        Assertions.ViolatesRule("compliance.unknown_persona", () => GrantValidator.Validate(phiGrant, _fixture.Compliance, With(Persona.Define(Definition(id: "other"), _fixture.Compliance, _fixture.Now)), _fixture.Now));
        Assertions.ViolatesRule("persona.not_usable", () => GrantValidator.Validate(phiGrant, _fixture.Compliance, With(Persona.Define(Definition(status: PersonaStatus.Reserved), _fixture.Compliance, _fixture.Now)), _fixture.Now));
        Assertions.ViolatesRule("persona.category_not_allowed", () => GrantValidator.Validate(phiGrant, _fixture.Compliance, With(Persona.Define(Definition(categories: []), _fixture.Compliance, _fixture.Now)), _fixture.Now));
        Assert.Single(GrantValidator.Validate(phiGrant, _fixture.Compliance, With(Persona.Define(Definition(), _fixture.Compliance, _fixture.Now)), _fixture.Now));
    }

    /// <summary>A profile's assurance requirement for a regulated category is enforced on grants.</summary>
    [Fact]
    public void AssuranceRequirement_IsEnforced()
    {
        var profile = Profiles.Load("hipaa") with { AssuranceRequirements = new Dictionary<string, AssuranceLevels> { ["phi"] = new(2, 2, 1) } };
        var compliance = ComplianceComposer.Compose([profile]);
        var server = _fixture.Server();
        GrantReferences With(AssuranceLevels? assurance) => new(
            new Dictionary<string, Domain.Catalog.McpServer> { [server.Key] = server },
            new Dictionary<string, Persona> { ["pharmacy_user"] = Persona.Define(Definition() with { Assurance = assurance }, compliance, _fixture.Now) });

        Assertions.ViolatesRule("persona.assurance_insufficient", () => GrantValidator.Validate(_fixture.Terms().Grants, compliance, With(new AssuranceLevels(2, 1, 1)), _fixture.Now));
        Assertions.ViolatesRule("persona.assurance_insufficient", () => GrantValidator.Validate(_fixture.Terms().Grants, compliance, With(null), _fixture.Now));
        Assert.Single(GrantValidator.Validate(_fixture.Terms().Grants, compliance, With(new AssuranceLevels(2, 2, 2)), _fixture.Now));
    }

    /// <summary>Identity state survives an update of the registration; a disabled identity cannot come back.</summary>
    [Fact]
    public void IdentityState_IsKeptAcrossUpdates()
    {
        var fixture = new AgentFixture("hipaa:phi:baa");
        var agent = Agent.Register("agent-1", fixture.Definition(), fixture.Compliance, fixture.Now);
        var environment = agent.Environments[0].EnvironmentType;

        agent.SetIdentityState(environment, IdentityState.Suspended, "investigation", fixture.Now);
        agent.Update(fixture.Definition() with { Name = "Renamed" }, fixture.Compliance, fixture.Now);

        Assert.Equal(IdentityState.Suspended, agent.Environments[0].State);
        agent.SetIdentityState(environment, IdentityState.Disabled, "compromised", fixture.Now);
        Assertions.ViolatesRule("agent.identity_disabled", () => agent.SetIdentityState(environment, IdentityState.Active, "restore", fixture.Now));
    }

    /// <summary>
    /// persona-assurance: the gateway requirement is the persona's AAL raised to the profile's (AAL2 by default) for the regulated
    /// data reached, and an IAL only for an external persona that reaches regulated data.
    /// </summary>
    [Fact]
    public void GatewayRequirements_FollowPersonaAndReach()
    {
        var profile = Profiles.Load("hipaa") with { AssuranceRequirements = new Dictionary<string, AssuranceLevels> { ["phi"] = new(2, 3, 1) } };
        var compliance = ComplianceComposer.Compose([profile]);
        var internalPersona = Persona.Define(Definition(assurance: new AssuranceLevels(1, 2, 1)), compliance, _fixture.Now);
        var externalPersona = Persona.Define(Definition(id: "member") with { Audience = PersonaAudience.External, Assurance = new AssuranceLevels(3, 3, 1) }, compliance, _fixture.Now);

        Assert.Equal(new PersonaRequirements(3, null), PersonaRequirements.For(internalPersona, ["claims"], compliance));
        Assert.Equal(new PersonaRequirements(2, null), PersonaRequirements.For(internalPersona, ["formulary"], compliance));
        Assert.Equal(new PersonaRequirements(3, 3), PersonaRequirements.For(externalPersona, ["claims"], compliance));
        Assert.Equal(new PersonaRequirements(3, null), PersonaRequirements.For(externalPersona, ["formulary"], compliance));

        var unrequired = Persona.Define(Definition(assurance: new AssuranceLevels(1, 1, 1)), _fixture.Compliance, _fixture.Now);
        Assert.Equal(new PersonaRequirements(2, null), PersonaRequirements.For(unrequired, ["claims"], _fixture.Compliance));
        Assert.Equal(new PersonaRequirements(1, null), PersonaRequirements.For(unrequired, ["formulary"], _fixture.Compliance));
    }

    /// <summary>
    /// A definition for the HIPAA <c>pharmacy_user</c> persona.
    /// </summary>
    private static PersonaDefinition Definition(
        string id = "pharmacy_user", string[]? categories = null, AssuranceLevels? assurance = null, DateOnly? reviewBy = null, PersonaStatus status = PersonaStatus.Live) =>
        new(id, "Pharmacy staff", PersonaAudience.Internal, "entra-corporate", assurance ?? new AssuranceLevels(2, 2, 2), categories ?? ["phi"], null, reviewBy, status);
}
