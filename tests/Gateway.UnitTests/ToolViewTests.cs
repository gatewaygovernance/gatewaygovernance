using Gateway.Policy.Authorization;
using Platform.Policy;

namespace Gateway.UnitTests;

/// <summary>
/// The agent's tool view: default deny, persona and data-class filtering, attestation, and collision namespacing.
/// </summary>
public sealed class ToolViewTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <summary>Break-glass grants past their expiry are excluded even when the cached policy still lists them.</summary>
    [Fact]
    public void View_ExcludesExpiredBreakGlassGrants()
    {
        var expired = new PolicyGrantDto("p", "s", "t", ["claims"], null, true, Now.AddSeconds(-1));
        var live = new PolicyGrantDto("p", "s", "t", ["claims"], null, true, Now.AddMinutes(5));
        var server = Server("s", Tool("t", ["claims"]));

        Assert.Empty(new ToolView(Policy([expired], [server]), "p", Now).Tools);
        Assert.True(Assert.Single(new ToolView(Policy([live], [server]), "p", Now).Tools).Grant.BreakGlass);
    }

    /// <summary>Only tools granted to the caller's persona are visible.</summary>
    [Fact]
    public void View_FiltersByPersona()
    {
        var policy = Policy([Grant("pharmacy_user", "claims", "lookup", ["claims"])], [Server("claims", Tool("lookup", ["claims"]))]);

        Assert.Single(new ToolView(policy, "pharmacy_user", Now).Tools);
        Assert.Empty(new ToolView(policy, "member", Now).Tools);
        Assert.Empty(new ToolView(policy, null, Now).Tools);
    }

    /// <summary>A grant that does not cover every data class the tool touches exposes nothing.</summary>
    [Fact]
    public void View_RequiresAllDataClassesGranted()
    {
        var policy = Policy([Grant("p", "s", "t", ["claims"])], [Server("s", Tool("t", ["claims", "clinical"]))]);

        Assert.Empty(new ToolView(policy, "p", Now).Tools);
    }

    /// <summary>A non-production identity never sees a tool touching a regulated category, even when granted (nonprod-data).</summary>
    /// <param name="environment">Policy environment.</param>
    /// <param name="visible">Whether the regulated tool is visible.</param>
    [Theory]
    [InlineData("prod", true)]
    [InlineData("staging", false)]
    [InlineData("dev", false)]
    public void View_HidesRegulatedToolsOutsideProduction(string environment, bool visible)
    {
        var compliance = new ComplianceSettingsDto([], [], [], 6, true, ["phi"]);
        var server = Server("s", Tool("phi_tool", ["claims"], sensitiveCategories: ["phi"]), Tool("public_tool", ["formulary"]));
        var policy = Policy([Grant("p", "s", "phi_tool", ["claims"]), Grant("p", "s", "public_tool", ["formulary"])], [server]) with
        {
            Environment = environment,
            Compliance = compliance,
        };

        var names = new ToolView(policy, "p", Now).Tools.Select(t => t.ExposedName).ToList();

        Assert.Equal(visible ? ["phi_tool", "public_tool"] : ["public_tool"], names.Order(StringComparer.Ordinal));
    }

    /// <summary>Unattested tools are never exposed.</summary>
    [Fact]
    public void View_HidesUnattestedTools()
    {
        var policy = Policy([Grant("p", "s", "t", ["claims"])], [Server("s", Tool("t", ["claims"], attested: false))]);

        Assert.Empty(new ToolView(policy, "p", Now).Tools);
    }

    /// <summary>Names are unchanged unless two servers collide, in which case both are namespaced.</summary>
    [Fact]
    public void View_NamespacesOnlyCollidingNames()
    {
        var policy = Policy(
            [Grant("p", "a", "search", ["claims"]), Grant("p", "b", "search", ["claims"]), Grant("p", "a", "lookup", ["claims"])],
            [Server("a", Tool("search", ["claims"]), Tool("lookup", ["claims"])), Server("b", Tool("search", ["claims"]))]);

        var names = new ToolView(policy, "p", Now).Tools.Select(t => t.ExposedName).ToList();

        Assert.Equal(["a__search", "b__search", "lookup"], names);
    }

    /// <summary>
    /// A tool named like another server's prefixed name is never exposed, and the agent's other tools still resolve
    /// instead of the view failing.
    /// </summary>
    [Fact]
    public void View_RefusesNamesThatImitatePrefixes()
    {
        var policy = Policy(
            [Grant("p", "a", "search", ["claims"]), Grant("p", "b", "search", ["claims"]), Grant("p", "c", "a__search", ["claims"])],
            [Server("a", Tool("search", ["claims"])), Server("b", Tool("search", ["claims"])), Server("c", Tool("a__search", ["claims"]))]);

        var view = new ToolView(policy, "p", Now);

        Assert.Equal(["a__search", "b__search"], view.Tools.Select(t => t.ExposedName));
        Assert.Equal("a", view.Find("a__search")!.Server.Key);
    }

    /// <summary>
    /// Shadow tools relax only the grant: the persona must be listed and meet its assurance, regulated tools stay hidden
    /// outside production, and inspection gets the persona's contract-granted data classes, not the tool's.
    /// </summary>
    [Fact]
    public void ShadowTools_KeepEveryRuleButTheGrant()
    {
        var compliance = new ComplianceSettingsDto([], [], [], 6, true, ["phi"]);
        var server = Server("s", Tool("granted", ["claims"]), Tool("ungranted", ["clinical"]), Tool("phi_tool", ["claims"], sensitiveCategories: ["phi"]));
        var policy = Policy([Grant("p", "s", "granted", ["claims"])], [server]) with
        {
            Environment = "staging",
            Compliance = compliance,
            Personas = [new PolicyPersonaDto("p", null, 1, null)],
        };
        var strict = policy with { Personas = [new PolicyPersonaDto("p", null, 3, null)] };

        var shadow = ShadowTools.For(policy, Subject("p"), Now).Single(t => t.ExposedName == "ungranted");

        Assert.DoesNotContain(ShadowTools.For(policy, Subject("p"), Now), t => t.ExposedName == "phi_tool");
        Assert.Equal(["claims"], shadow.Grant.DataClasses);
        Assert.Empty(ShadowTools.For(policy, Subject("unlisted"), Now));
        Assert.Empty(ShadowTools.For(policy with { Personas = null }, Subject("p"), Now));
        Assert.Empty(ShadowTools.For(strict, Subject("p"), Now));
    }

    /// <summary>
    /// A validated subject token for a persona (minimum assurance).
    /// </summary>
    private static Platform.Identity.ValidatedIdentity Subject(string persona) =>
        new("humans", Platform.Identity.TokenRole.Subject, "u1", "https://humans.test", new Dictionary<string, object>(), Now.AddMinutes(5), persona);

    /// <summary>
    /// Builds a policy.
    /// </summary>
    private static EffectivePolicyDto Policy(PolicyGrantDto[] grants, CatalogServerDto[] servers) =>
        new(Guid.NewGuid(), "agent", "Agent", "active", "prod", "spn", Guid.NewGuid(), Guid.NewGuid(), 1, null, grants, servers);

    /// <summary>
    /// Builds a grant.
    /// </summary>
    private static PolicyGrantDto Grant(string persona, string server, string tool, string[] dataClasses) =>
        new(persona, server, tool, dataClasses, null);

    /// <summary>
    /// Builds a server.
    /// </summary>
    private static CatalogServerDto Server(string key, params CatalogToolDto[] tools) =>
        new(key, key, $"https://{key}.test/mcp", "1.0.0", $"api://{key}", "passthrough-mtls", false, tools);

    /// <summary>
    /// Builds a tool.
    /// </summary>
    private static CatalogToolDto Tool(string name, string[] dataClasses, bool attested = true, string[]? sensitiveCategories = null) =>
        new(name, "d", "{}", null, dataClasses, sensitiveCategories ?? [], null, attested, "h");
}
