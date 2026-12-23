using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Audit;
using Platform.Policy;

namespace Gateway.IntegrationTests;

/// <summary>
/// End to end (plan item 4.12): a backend tool returns sensitive data; inspection blocks, redacts or flags it according to
/// the active compliance profiles and the persona's grant; every call yields a payload-free audit event carrying the
/// profile-required fields; security-relevant events reach the SIEM. Runs under healthcare and financial profile sets.
/// </summary>
public sealed class InspectionAuditE2ETests : GatewayTestBase
{
    private const string HealthPersona = TestPolicies.Persona;
    private const string FinancePersona = "customer_service_rep";

    /// <summary>A tool that returns more than it declares (a date of birth) is blocked, audited and sent to the SIEM.</summary>
    [Fact]
    public async Task Health_UndeclaredData_IsBlockedAndAudited()
    {
        UsePolicy(TestCompliance.Health, HealthPersona, ("member_profile", ["eligibility"], null));
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("member_profile", new JsonObject { ["memberId"] = "W123456789" });

        Assert.Equal((HttpStatusCode.Forbidden, "inspection_blocked"), (reply.Status, reply.Reason));
        var audit = new AuditProbe(Gateway.Services);
        var auditEvent = await audit.ToolCallAsync("member_profile");
        Assert.Equal((AuditDecisions.Deny, "inspection_blocked", "blocked"), (auditEvent.Decision, auditEvent.Reason, auditEvent.InspectionOutcome));
        Assert.Equal(1, auditEvent.InspectionViolations["health-record/date-of-birth"]);
        Assert.Equal((AgentPrincipal, "human-1", HealthPersona, "1.0.0"), (auditEvent.AgentPrincipal, auditEvent.SubjectId, auditEvent.Persona, auditEvent.ServerVersion));
        Assert.Equal(["hipaa"], auditEvent.ComplianceProfiles);
        Assert.Empty(AuditFields.Missing(auditEvent, TestCompliance.Health.AuditRequiredFields));
        AssertPayloadFree(auditEvent, "W123456789", "04/12/1961", "eligible through");
        Assert.True(await EventProbe.EventuallyAsync(() => audit.Siem.Delivered.Any(e => e.EventId == auditEvent.EventId)));
        Assert.True(await EventProbe.EventuallyAsync(() => audit.Audit.Delivered.Any(e => e.EventType == AuditEventTypes.GuardrailDecision && e.TraceId == auditEvent.TraceId)));
        var guardrail = audit.Audit.Delivered.Single(e => e.EventType == AuditEventTypes.GuardrailDecision && e.TraceId == auditEvent.TraceId);
        Assert.Equal(("blocked", "health-record/date-of-birth"), (guardrail.Decision, guardrail.Reason));
    }

    /// <summary>Declared, granted data passes untouched; the audit records what was observed; nothing goes to the SIEM.</summary>
    [Fact]
    public async Task Health_DeclaredData_Passes()
    {
        UsePolicy(TestCompliance.Health, HealthPersona, ("member_profile", ["eligibility", "demographics"], null));
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("member_profile", new JsonObject { ["memberId"] = "W123456789" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Contains("DOB: 04/12/1961", reply.Result!["content"]![0]!["text"]!.ToString());
        var audit = new AuditProbe(Gateway.Services);
        var auditEvent = await audit.ToolCallAsync("member_profile");
        Assert.Equal((AuditDecisions.Allow, "passed"), (auditEvent.Decision, auditEvent.InspectionOutcome));
        Assert.Equal(["demographics", "eligibility"], auditEvent.ObservedDataClasses);
        Assert.DoesNotContain(audit.Siem.Delivered, e => e.EventId == auditEvent.EventId);
    }

    /// <summary>Flag mode (contact PII) forwards the result and raises a security event.</summary>
    [Fact]
    public async Task Health_ContactDetails_AreFlagged()
    {
        UsePolicy(TestCompliance.Health, HealthPersona, ("member_contact", ["eligibility"], null));
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("member_contact", new JsonObject { ["memberId"] = "W123456789" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Contains("pat.member@example.com", reply.Result!["content"]![0]!["text"]!.ToString());
        var audit = new AuditProbe(Gateway.Services);
        var auditEvent = await audit.ToolCallAsync("member_contact");
        Assert.Equal((AuditDecisions.Allow, "flagged"), (auditEvent.Decision, auditEvent.InspectionOutcome));
        Assert.True(await EventProbe.EventuallyAsync(() => audit.Siem.Delivered.Any(e => e.EventId == auditEvent.EventId)));
    }

    /// <summary>A tool registered with <c>redact</c> masks what the profile would only flag.</summary>
    [Fact]
    public async Task Health_ToolRedactOverride_MasksContactDetails()
    {
        UsePolicy(TestCompliance.Health, HealthPersona, ("member_contact", ["eligibility"], "redact"));
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("member_contact", new JsonObject { ["memberId"] = "W123456789" });

        Assert.Equal("Member W123456789 prefers e-mail: [REDACTED:email]", reply.Result!["content"]![0]!["text"]!.ToString());
        Assert.Equal(1, (await new AuditProbe(Gateway.Services).ToolCallAsync("member_contact")).RedactedSpans);
    }

    /// <summary>Under the financial profiles a card number is blocked unless the persona is granted <c>pan</c>; the PCI-required source address is recorded.</summary>
    /// <param name="grantPan">Whether the grant includes <c>pan</c>.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Finance_CardNumber_DependsOnGrant(bool grantPan)
    {
        string[] classes = grantPan ? ["card-transaction", "pan"] : ["card-transaction"];
        UsePolicy(TestCompliance.Finance, FinancePersona, ("card_transaction", classes, null));
        var client = await InitializedAgentAsync(FinancePersona);

        var reply = await client.CallToolAsync("card_transaction", new JsonObject { ["transactionId"] = "T-1001" });

        Assert.Equal(grantPan ? HttpStatusCode.OK : HttpStatusCode.Forbidden, reply.Status);
        var auditEvent = await new AuditProbe(Gateway.Services).ToolCallAsync("card_transaction");
        Assert.Equal(grantPan ? "passed" : "blocked", auditEvent.InspectionOutcome);
        Assert.Equal(["glba", "pci-dss"], auditEvent.ComplianceProfiles.Order());
        Assert.NotNull(auditEvent.SourceAddress);
        Assert.Empty(AuditFields.Missing(auditEvent, TestCompliance.Finance.AuditRequiredFields));
        AssertPayloadFree(auditEvent, "4111", "T-1001");
    }

    /// <summary>Identity failures are audited (no agent) and forwarded to the SIEM.</summary>
    [Fact]
    public async Task IdentityFailure_IsAuditedAsDeny()
    {
        var reply = await new McpTestClient(Gateway.CreateClient(), Gateway.HumanIssuer.Token("x"), Gateway.HumanIssuer.Token("y")).InitializeAsync();

        Assert.Equal("issuer_not_trusted", reply.Reason);
        var audit = new AuditProbe(Gateway.Services);
        var auditEvent = await audit.EventAsync(e => e.Reason == "issuer_not_trusted");
        Assert.Equal((AuditDecisions.Deny, (string?)null), (auditEvent.Decision, auditEvent.AgentPrincipal));
        Assert.True(await EventProbe.EventuallyAsync(() => audit.Siem.Delivered.Any(e => e.EventId == auditEvent.EventId)));
    }

    /// <summary>
    /// Registers the default agent with the given tools on the test server, each granted with its declared classes.
    /// </summary>
    private void UsePolicy(ComplianceSettingsDto compliance, string persona, params (string Tool, string[] Classes, string? Mode)[] tools)
    {
        var server = TestPolicies.Server() with
        {
            Tools = tools.Select(t => TestCatalog.Get(t.Tool) with { DataClasses = t.Classes, SensitiveCategories = [], InspectionMode = t.Mode }).ToList(),
        };
        Gateway.Policies.Set(TestPolicies.ClaimsAgent(AgentPrincipal, compliance: compliance) with
        {
            Grants = tools.Select(t => new PolicyGrantDto(persona, TestPolicies.ServerKey, t.Tool, t.Classes, 100)).ToList(),
            Servers = [server],
        });
    }

    /// <summary>
    /// Asserts that none of the given payload fragments appear in the stored event.
    /// </summary>
    private static void AssertPayloadFree(AuditEvent auditEvent, params string[] fragments)
    {
        var json = AuditProbe.Json(auditEvent);
        foreach (var fragment in fragments) Assert.DoesNotContain(fragment, json, StringComparison.Ordinal);
    }
}
