using System.Net;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;
using Registry.Contracts.Compliance;
using Registry.Contracts.Import;
using Registry.Contracts.Reports;
using Registry.Contracts.Vendors;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// The same registry build running a financial-services configuration (PCI DSS + GLBA). Nothing here changes code:
/// only the active compliance profiles differ from the HIPAA tests.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class FinancePortabilityTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <inheritdoc />
    protected override IReadOnlyList<string> ProfileIds => ["pci-dss", "glba"];

    /// <summary>The published vocabulary is the finance one.</summary>
    [Fact]
    public async Task Compliance_ExposesFinanceVocabulary()
    {
        var compliance = await As(TestUsers.Reader).SendOkAsync<ComplianceContextDto>(HttpMethod.Get, "/v1/compliance");

        Assert.Equal(new[] { "cardholder", "npi" }, compliance.Categories.Select(c => c.Id).Order());
        Assert.Contains("teller", compliance.Personas);
        Assert.DoesNotContain("baa", compliance.AgreementTypes);
        Assert.Equal("block", compliance.Detectors["payment-card"]);
        Assert.Equal(1, compliance.Retention.MinimumYears);
    }

    /// <summary>The finance sample imports, and reports count cardholder and NPI agents.</summary>
    [Fact]
    public async Task FinanceSample_ImportsAndReports()
    {
        var response = await As(TestUsers.Editor).ImportAsync(RepositoryPaths.ReadAgentsFile("sample-agents-finance.yaml"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await response.ReadAsync<ImportResult>()).Agents.Created);

        var summary = await As(TestUsers.Reader).SendOkAsync<SummaryReport>(HttpMethod.Get, "/v1/reports/summary");
        Assert.Equal(2, summary.RegulatedDataAgents);
        Assert.Equal(1, summary.BySensitiveCategory.Single(c => c.Key == "cardholder").Count);
    }

    /// <summary>Healthcare vocabulary is rejected when the healthcare profile is not active.</summary>
    [Fact]
    public async Task HealthcareVocabulary_IsRejected()
    {
        var editor = As(TestUsers.Editor);
        var sponsor = await editor.CreatePersonAsync("fin-sponsor@example.test");
        var theme = await editor.CreateThemeAsync("Payments");
        var vendor = await editor.CreateVendorAsync("Card Vendor");

        var agentResponse = await editor.SendAsync(
            HttpMethod.Post, "/v1/agents", RegistryApiDriver.AgentRequestFor("phi-agent", sponsor.Id, theme.Id, vendor.Id, "phi"));
        var baaResponse = await editor.SendAsync(
            HttpMethod.Put,
            $"/v1/vendors/{vendor.Id}/agreements",
            new VendorAgreementDto("baa", AgreementStatus.Active, new DateOnly(2026, 1, 1), null, null));

        Assert.Contains("compliance.unknown_category", await agentResponse.ViolationCodesAsync());
        Assert.Contains("compliance.unknown_agreement_type", await baaResponse.ViolationCodesAsync());
    }

    /// <summary>A cardholder-data agent cannot be approved until its vendor holds a PCI Attestation of Compliance.</summary>
    [Fact]
    public async Task CardholderAgent_RequiresPciAoc()
    {
        var editor = As(TestUsers.Editor);
        var sponsor = await editor.CreatePersonAsync("pay-sponsor@example.test");
        var theme = await editor.CreateThemeAsync("Disputes");
        var vendor = await editor.CreateVendorAsync("Model Vendor", "soc2-type2");
        var agent = await editor.RegisterAgentAsync(RegistryApiDriver.AgentRequestFor("dispute-agent", sponsor.Id, theme.Id, vendor.Id, "cardholder", riskTier: 2));
        var assessment = await editor.SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(2, "summary", null));
        await As(TestUsers.Approver).SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/approvals", new RiskApprovalRequest("Registry.Approver", null));

        var response = await As(TestUsers.Approver).TransitionAsync(agent.Id, LifecycleState.Approved);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("pci-aoc", await response.Content.ReadAsStringAsync());
    }
}
