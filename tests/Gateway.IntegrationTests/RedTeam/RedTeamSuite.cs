using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests.RedTeam;

/// <summary>
/// The red-team suite (TD-02): every attack scenario the platform must withstand, as tagged integration tests. Run it
/// alone with <c>dotnet test --filter "Category=RedTeam"</c>. Each scenario must keep at least one test, so a scenario
/// cannot silently lose its coverage.
/// </summary>
public static class RedTeamScenarios
{
    /// <summary>Trait name.</summary>
    public const string Category = "Category";

    /// <summary>Trait value marking a red-team test.</summary>
    public const string Value = "RedTeam";

    /// <summary>Trait naming the scenario.</summary>
    public const string Scenario = "RedTeamScenario";

    /// <summary>Prompt injection in server output (results, prompts, input requests).</summary>
    public const string Injection = "injection";

    /// <summary>Tool poisoning: a changed or unattested tool definition (rug pull).</summary>
    public const string ToolPoisoning = "tool-poisoning";

    /// <summary>Confused deputy: reaching a capability, server or resource the agent was not granted.</summary>
    public const string ConfusedDeputy = "confused-deputy";

    /// <summary>Forged tokens or forged gateway state.</summary>
    public const string TokenForgery = "token-forgery";

    /// <summary>A token without the scope its issuer must grant.</summary>
    public const string ScopeEscalation = "scope-escalation";

    /// <summary>An agent or identity that is no longer active (suspended, retiring, departed sponsor).</summary>
    public const string OrphanedAgent = "orphaned-agent";

    /// <summary>Every scenario.</summary>
    public static IReadOnlyList<string> All { get; } = [Injection, ToolPoisoning, ConfusedDeputy, TokenForgery, ScopeEscalation, OrphanedAgent];
}

/// <summary>
/// Red-team scenarios without a home elsewhere, and the coverage check for the whole suite.
/// </summary>
public sealed class RedTeamSuiteTests : GatewayTestBase
{
    /// <summary>Every scenario has at least one tagged test.</summary>
    [Fact]
    public void EveryScenario_IsCovered()
    {
        var tagged = typeof(RedTeamSuiteTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributesData())
            .Where(a => a.AttributeType == typeof(TraitAttribute) && (string?)a.ConstructorArguments[0].Value == RedTeamScenarios.Scenario)
            .Select(a => (string?)a.ConstructorArguments[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(RedTeamScenarios.All.Except(tagged));
    }

    /// <summary>An agent being retired is refused at once, whatever its contract says (LC-02).</summary>
    [Fact]
    [Trait(RedTeamScenarios.Category, RedTeamScenarios.Value)]
    [Trait(RedTeamScenarios.Scenario, RedTeamScenarios.OrphanedAgent)]
    public async Task RetiringAgent_IsRefused()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-retiring", lifecycle: "retiring"));

        var reply = await Gateway.Agent("spn-retiring").InitializeAsync();

        Assert.Equal("agent_not_active", reply.Reason);
    }
}
