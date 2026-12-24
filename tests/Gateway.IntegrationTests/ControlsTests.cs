using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Audit;

namespace Gateway.IntegrationTests;

/// <summary>
/// ADR-0011 in the running gateway: the effective controls are reported to administrators and audited at startup,
/// deprecated settings appear as legacy sources, and the gateway serves without a controls file at all.
/// </summary>
public sealed class ControlsTests : GatewayTestBase
{
    /// <summary>The report lists every gateway control, all enforcing; a deprecated test setting shows as a legacy override.</summary>
    [Fact]
    public async Task Report_ListsControls_AndIsAudited()
    {
        var response = await Gateway.Admin().GetAsync("/admin/v1/controls");
        var report = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("mcp-gateway", report["component"]!.GetValue<string>());
        Assert.Equal("registry", report["integrations"]!["policy"]!.GetValue<string>());
        var controls = report["controls"]!.AsArray().ToDictionary(c => c!["id"]!.GetValue<string>());
        Assert.Equal(["admin-mfa", "backend-mtls", "contract-authorization", "manifest-pinning", "nonprod-data", "persona-assurance", "rate-limits", "result-inspection", "session-limit", "token-claim-screening", "token-scopes", "write-approval"], controls.Keys.Order(StringComparer.Ordinal));
        Assert.All(controls, c => Assert.Equal("enforce", c.Value!["mode"]!.GetValue<string>()));
        Assert.Contains(controls["token-scopes"]!["overrides"]!.AsArray(), o => o!["source"]!.GetValue<string>() == "legacy" && o["mode"]!.GetValue<string>() == "off");

        var audited = await new AuditProbe(Gateway.Services).EventAsync(e => e.EventType == AuditEventTypes.ControlsEffective);
        Assert.Equal(("mcp-gateway", "startup"), (audited.Source, audited.Reason));
        Assert.Contains("\"token-scopes\"", audited.After, StringComparison.Ordinal);
    }

    /// <summary>The report is admin-plane only.</summary>
    [Fact]
    public async Task Report_RequiresAdmin() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await Gateway.Admin(mfa: false).GetAsync("/admin/v1/controls")).StatusCode);
}

/// <summary>
/// Audit mode from a controls file under an approved exception: a would-be denial is let through and recorded on the
/// request's audit event with reason <c>audit:{control}:{reason}</c>.
/// </summary>
public sealed class ControlsAuditModeTests : GatewayTestBase, IDisposable
{
    private readonly string _file = ControlsFiles.Write($"token-claim-screening: {{ mode: audit, exception: {{ id: {TestExceptionApprovals.ApprovedPrefix}-1, expires: {ControlsFiles.InThirtyDays} }} }}");

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Controls:File"] = _file };

    /// <summary>A subject token carrying a member id passes under token-claim-screening audit and is recorded.</summary>
    [Fact]
    public async Task SensitiveClaim_InAuditMode_IsRecordedNotRefused()
    {
        var reply = await new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), ControlsFiles.HumanWithMemberId(Gateway)).InitializeAsync();

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var audited = await new AuditProbe(Gateway.Services).EventAsync(e => e.Method == "initialize" && e.Reason is not null);
        Assert.Equal("audit:token-claim-screening:token_claims_sensitive", audited.Reason);
        Assert.True(audited.IsSecurityRelevant);
    }

    /// <summary>The report shows the exception as confirmed.</summary>
    [Fact]
    public async Task Report_ShowsConfirmedException()
    {
        var report = JsonNode.Parse(await (await Gateway.Admin().GetAsync("/admin/v1/controls")).Content.ReadAsStringAsync())!;
        var control = report["controls"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == "token-claim-screening")!;

        Assert.Equal(("audit", true), (control["mode"]!.GetValue<string>(), control["exception"]!["confirmed"]!.GetValue<bool>()));
    }

    /// <inheritdoc />
    public void Dispose() => File.Delete(_file);
}

/// <summary>
/// An exception the approval source does not confirm does not apply: the control stays enforced (fail secure).
/// </summary>
public sealed class ControlsUnapprovedExceptionTests : GatewayTestBase, IDisposable
{
    private readonly string _file = ControlsFiles.Write($"token-claim-screening: {{ mode: audit, exception: {{ id: EXC-UNAPPROVED-1, expires: {ControlsFiles.InThirtyDays} }} }}");

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Controls:File"] = _file };

    /// <summary>The sensitive claim is refused despite the file's audit mode.</summary>
    [Fact]
    public async Task UnconfirmedException_KeepsControlEnforced()
    {
        var reply = await new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), ControlsFiles.HumanWithMemberId(Gateway)).InitializeAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "token_claims_sensitive"), (reply.Status, reply.Reason));
    }

    /// <inheritdoc />
    public void Dispose() => File.Delete(_file);
}

/// <summary>
/// A floor the policy sets for an agent outranks a contract's shadow period: the registry can keep a control enforced.
/// </summary>
public sealed class ControlFloorTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Gateway:AllowShadowMode"] = "true" };

    /// <summary>With a contract-authorization floor of enforce, an ungranted tool is refused even during the shadow period.</summary>
    [Fact]
    public async Task Floor_OutranksShadowPeriod()
    {
        var policy = TestPolicies.ClaimsAgent(AgentPrincipal) with { ShadowUntil = DateTimeOffset.UtcNow.AddDays(1) };
        Gateway.Policies.Set(policy with { ControlFloors = new Dictionary<string, string> { ["contract-authorization"] = "enforce" } });
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("member_profile", new JsonObject { ["memberId"] = "M1" });

        Assert.Equal("tool_unknown", reply.Reason);
    }
}

/// <summary>
/// Helpers for writing controls files in tests.
/// </summary>
internal static class ControlsFiles
{
    /// <summary>An expiry 30 days out, within every limit.</summary>
    public static string InThirtyDays => DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes a gateway controls file with the given <c>controls</c> entries.
    /// </summary>
    /// <param name="entries">YAML entries under <c>controls</c>, one per line.</param>
    /// <returns>The file path.</returns>
    public static string Write(params string[] entries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mcp-gateway-controls-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, "component: mcp-gateway\ncontrols:\n" + string.Concat(entries.Select(e => $"  {e}\n")));
        return path;
    }

    /// <summary>
    /// A subject token carrying a health-plan member id in a claim.
    /// </summary>
    /// <param name="gateway">The gateway under test.</param>
    /// <returns>The token.</returns>
    public static string HumanWithMemberId(TestGatewayFactory gateway) =>
        gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona, ["member_id"] = "M12345678" });
}
