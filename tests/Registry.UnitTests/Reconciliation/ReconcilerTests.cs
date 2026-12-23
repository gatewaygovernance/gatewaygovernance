using Registry.Domain.Agents;
using Registry.Infrastructure.Reconciliation;

namespace Registry.UnitTests.Reconciliation;

/// <summary>
/// Reconciliation logic (plan item 6.10, RG-I03): each kind of seeded drift is detected, and a consistent estate
/// reports none.
/// </summary>
public sealed class ReconcilerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Active = Guid.NewGuid();
    private static readonly Guid Retired = Guid.NewGuid();

    private static readonly IReadOnlyList<AgentSnapshot> Agents =
    [
        new(Active, "agent-active", LifecycleState.Active, ["sp-active"]),
        new(Retired, "agent-retired", LifecycleState.Retired, ["sp-retired"]),
    ];

    /// <summary>A consistent estate has no drift.</summary>
    [Fact]
    public void ConsistentEstate_HasNoDrift()
    {
        IReadOnlyList<DirectoryPrincipal> directory = [new("sp-active", "app-1", "Active agent", true), new("sp-retired", "app-2", "Retired agent", false)];
        IReadOnlyList<EnforcementEntry> enforcement = [new(Reconciler.Mirror, Active, "throttled", null), new("mcp-gateway", Active, "throttled", null)];

        Assert.Empty(Reconciler.Compare(Agents, directory, enforcement, ["mcp-gateway"], Now));
    }

    /// <summary>Every kind of drift is reported.</summary>
    [Fact]
    public void SeededDrift_IsDetected()
    {
        IReadOnlyList<DirectoryPrincipal> directory =
        [
            new("sp-shadow", "app-9", "Shadow agent", true),
            new("sp-retired", "app-2", "Retired agent", true),
        ];
        var unknownAgent = Guid.NewGuid();
        IReadOnlyList<EnforcementEntry> enforcement =
        [
            new(Reconciler.Mirror, Active, "suspended", null),
            new("mcp-gateway", Active, "normal", null),
            new("mcp-gateway", unknownAgent, "denied", null),
            new("mcp-gateway", null, "denied", null),
        ];

        var kinds = Reconciler.Compare(Agents, directory, enforcement, ["mcp-gateway"], Now).Select(d => (d.Kind, d.Subject)).ToList();

        Assert.Contains(("unregistered-principal", "sp-shadow"), kinds);
        Assert.Contains(("missing-principal", "agent-active"), kinds);
        Assert.Contains(("retired-principal-enabled", "agent-retired"), kinds);
        Assert.Contains(("enforcement-unknown-agent", $"mcp-gateway/{unknownAgent}"), kinds);
        Assert.Contains(("enforcement-mismatch", $"mcp-gateway/{Active}"), kinds);
        Assert.Contains(("enforcement-mismatch", "mcp-gateway/deny-all"), kinds);
    }

    /// <summary>Principals are matched by application id as well as object id; disabled principals of active agents are drift.</summary>
    [Fact]
    public void PrincipalsMatchByAppIdAndDisabledIsDrift()
    {
        var drifts = Reconciler.Compare(
            [new AgentSnapshot(Active, "agent-active", LifecycleState.Active, ["app-1"])],
            [new DirectoryPrincipal("object-1", "app-1", "Active agent", false)],
            [],
            [],
            Now);

        Assert.Equal(("disabled-principal", "agent-active"), (Assert.Single(drifts).Kind, drifts[0].Subject));
    }

    /// <summary>Expired actions count as normal on both sides.</summary>
    [Fact]
    public void ExpiredActions_AreNormal()
    {
        IReadOnlyList<EnforcementEntry> enforcement = [new(Reconciler.Mirror, Active, "suspended", Now.AddMinutes(-1))];

        Assert.Empty(Reconciler.Compare(Agents, null, enforcement, ["mcp-gateway"], Now));
    }

    /// <summary>
    /// HI-03: a tag that contradicts the registry is a boundary mismatch naming the identity; a missing one is reported
    /// as untagged; matching tags and retired agents report nothing.
    /// </summary>
    [Fact]
    public void DirectoryTags_AreCheckedPerIdentity()
    {
        var expected = new[] { $"mcp-registry-id:{Active}", "mcp-environment:prod", "zone:east" };
        IReadOnlyList<AgentSnapshot> agents =
        [
            new(Active, "agent-active", LifecycleState.Active, ["sp-active"], [new IdentitySnapshot("prod", "sp-active", expected, true)]),
            new(Retired, "agent-retired", LifecycleState.Retired, ["sp-retired"], [new IdentitySnapshot("prod", "sp-retired", expected, false)]),
        ];
        IReadOnlyList<DirectoryPrincipal> conflicting = [new("sp-active", null, "Active", true, ["mcp-environment:dev", "zone:east"]), new("sp-retired", null, "Retired", false, [])];
        IReadOnlyList<DirectoryPrincipal> matching = [new("sp-active", null, "Active", true, [.. expected, "owner:team-a"]), new("sp-retired", null, "Retired", false, [])];

        var drifts = Reconciler.Compare(agents, conflicting, [], [], Now);

        var mismatch = Assert.Single(drifts, d => d.Kind == "boundary-mismatch");
        Assert.Equal((Active, "prod", "agent-active"), (mismatch.AgentId, mismatch.Environment, mismatch.Subject));
        Assert.Contains("mcp-environment:prod (directory has mcp-environment:dev)", mismatch.Detail, StringComparison.Ordinal);
        Assert.Contains(drifts, d => d.Kind == "untagged-principal" && d.Detail.Contains($"mcp-registry-id:{Active}", StringComparison.Ordinal));
        Assert.DoesNotContain(drifts, d => d.Subject == "agent-retired");
        Assert.Empty(Reconciler.Compare(agents, matching, [], [], Now));
    }
}
