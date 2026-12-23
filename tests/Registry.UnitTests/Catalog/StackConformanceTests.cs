using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Catalog;

/// <summary>
/// ADR-0013 slice 2: semantic version ordering, the approved-stack policy's results, and the manifest digest.
/// </summary>
public sealed class StackConformanceTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BeforePolicy = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly ApprovedStackPolicy Policy = new(
        new DateOnly(2026, 12, 1),
        new DateOnly(2027, 6, 30),
        ["2026-07-28", "2025-06-18"],
        [new ApprovedSdk("modelcontextprotocol-csharp", "2.0.0", new DateOnly(2027, 12, 31)), new ApprovedSdk("legacy-sdk", "1.0.0", new DateOnly(2026, 12, 31))],
        "1.2.0");

    /// <summary>Versions order numerically, with a pre-release below its release.</summary>
    [Fact]
    public void SemanticVersions_Order()
    {
        Assert.True(SemanticVersion.Parse("2.10.0").CompareTo(SemanticVersion.Parse("2.9.1")) > 0);
        Assert.True(SemanticVersion.Parse("2.0.0-rc.1").CompareTo(SemanticVersion.Parse("2.0.0")) < 0);
        Assert.Equal(0, SemanticVersion.Parse("1.2.3+build.5").CompareTo(SemanticVersion.Parse("1.2.3")));
        Assert.False(SemanticVersion.TryParse("v2", out _));
    }

    /// <summary>Each result follows the policy.</summary>
    [Fact]
    public void Policy_Results()
    {
        Assert.Equal(StackResult.Conforming, Policy.Evaluate(Stack(), Now, Now).Result);
        Assert.Equal(StackResult.ProtocolRefused, Policy.Evaluate(Stack(protocol: "2024-11-05"), Now, Now).Result);
        Assert.Equal(StackResult.NonConforming, Policy.Evaluate(Stack(version: "1.9.0"), Now, Now).Result);
        Assert.Equal(StackResult.NonConforming, Policy.Evaluate(Stack(scaffold: "1.1.0"), Now, Now).Result);
        Assert.Equal(StackResult.NonConforming, Policy.Evaluate(null, Now, Now).Result);

        var supportEnded = Policy.Evaluate(Stack(sdk: "legacy-sdk", version: "1.5.0"), Now, Now);
        Assert.Contains("left its support window", Assert.Single(supportEnded.Reasons), StringComparison.Ordinal);

        var legacy = Policy.Evaluate(Stack(version: "1.0.0"), BeforePolicy, Now);
        Assert.Equal((StackResult.Legacy, new DateOnly(2027, 6, 30)), (legacy.Result, legacy.SunsetOn));
        Assert.Equal(StackResult.NonConforming, Policy.Evaluate(Stack(version: "1.0.0"), BeforePolicy, new DateTimeOffset(2027, 7, 1, 0, 0, 0, TimeSpan.Zero)).Result);
        Assert.Empty(Policy.Validate());
        Assert.NotEmpty((Policy with { ProtocolVersions = [] }).Validate());
    }

    /// <summary>With the scaffold required, a server that declares none does not conform (MS-06, ADR-0020).</summary>
    [Fact]
    public void RequiredScaffolds_MustBeDeclared()
    {
        var policy = Policy with { ScaffoldRequired = true };

        var missing = policy.Evaluate(Stack() with { ScaffoldVersion = null }, Now, Now);

        Assert.Equal(StackResult.NonConforming, missing.Result);
        Assert.Contains("approved scaffold", Assert.Single(missing.Reasons), StringComparison.Ordinal);
        Assert.Equal(StackResult.Conforming, policy.Evaluate(Stack(), Now, Now).Result);
        Assert.Equal(StackResult.Conforming, Policy.Evaluate(Stack() with { ScaffoldVersion = null }, Now, Now).Result);
        Assert.NotEmpty((policy with { ScaffoldMinVersion = null }).Validate());
    }

    /// <summary>Agent runtimes are judged against the agent SDKs, without the scaffold rule.</summary>
    [Fact]
    public void AgentRuntimes_UseAgentSdks()
    {
        var policy = Policy with { AgentSdks = [new ApprovedSdk("agent-sdk", "3.0.0", null)] };

        Assert.Equal(StackResult.Conforming, policy.EvaluateAgent(Stack(sdk: "agent-sdk", version: "3.1.0", scaffold: "0.1.0"), Now, Now).Result);
        Assert.Equal(StackResult.NonConforming, policy.EvaluateAgent(Stack(), Now, Now).Result);
        Assert.Equal(StackResult.ProtocolRefused, policy.EvaluateAgent(Stack(sdk: "agent-sdk", version: "3.1.0", protocol: "2024-11-05"), Now, Now).Result);
        Assert.NotEmpty((policy with { AgentSdks = [new ApprovedSdk("x", "bad", null)] }).Validate());
    }

    /// <summary>The digest is stable for a manifest and changes with the stack.</summary>
    [Fact]
    public void ManifestDigest_TracksStack()
    {
        var fixture = new CatalogFixture();
        var definition = fixture.Definition() with { Stack = Stack() };
        var first = McpServer.Register(CatalogFixture.ServerKey, definition, fixture.Compliance, fixture.Policy, fixture.Now);
        var again = McpServer.Register(CatalogFixture.ServerKey, definition, fixture.Compliance, fixture.Policy, fixture.Now);
        var other = McpServer.Register(CatalogFixture.ServerKey, definition with { Stack = Stack(version: "2.1.0") }, fixture.Compliance, fixture.Policy, fixture.Now);

        Assert.Equal(ServerManifest.Digest(first), ServerManifest.Digest(again));
        Assert.NotEqual(ServerManifest.Digest(first), ServerManifest.Digest(other));
        Assert.Contains("\"sdkVersion\":\"2.2.0\"", ServerManifest.Canonical(first), StringComparison.Ordinal);
    }

    /// <summary>
    /// Builds a stack.
    /// </summary>
    private static ServerStack Stack(string sdk = "modelcontextprotocol-csharp", string version = "2.2.0", string? scaffold = "1.4.0", string protocol = "2026-07-28") =>
        new(sdk, version, scaffold, protocol);
}
