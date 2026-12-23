using System.Net;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;
using Registry.Contracts.Import;
using Registry.Contracts.Reports;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Registration campaign tooling (RG-A01, RG-I01) and inventory reports (RG-F04, RG-F05) under the HIPAA profile.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ImportAndReportTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    private static readonly string SampleDocument = RepositoryPaths.ReadAgentsFile("sample-agents.yaml");

    /// <summary>Importing the same document twice creates once and then reports everything unchanged.</summary>
    [Fact]
    public async Task Import_IsIdempotent()
    {
        await CatalogSampleConnectorsAsync();
        var editor = As(TestUsers.Editor);

        var first = await (await editor.ImportAsync(SampleDocument)).ReadAsync<ImportResult>();
        var second = await (await editor.ImportAsync(SampleDocument)).ReadAsync<ImportResult>();

        Assert.True(first.Applied);
        Assert.Equal(new ImportCounts(2, 0, 0), first.Agents);
        Assert.Equal(new ImportCounts(0, 0, 2), second.Agents);
        Assert.Equal(new ImportCounts(0, 0, 3), second.Persons);
        Assert.Equal(new ImportCounts(0, 0, 1), second.Vendors);
    }

    /// <summary>A dry run reports what would happen but saves nothing.</summary>
    [Fact]
    public async Task Import_DryRun_SavesNothing()
    {
        await CatalogSampleConnectorsAsync();
        var editor = As(TestUsers.Editor);

        var result = await (await editor.ImportAsync(SampleDocument, dryRun: true)).ReadAsync<ImportResult>();

        Assert.False(result.Applied);
        Assert.Equal(2, result.Agents.Created);
        Assert.Empty(await editor.SendOkAsync<List<AgentResponse>>(HttpMethod.Get, "/v1/agents"));
    }

    /// <summary>One bad item fails the whole import atomically and the error names the item.</summary>
    [Fact]
    public async Task Import_WithBadReference_IsAtomic()
    {
        var editor = As(TestUsers.Editor);
        const string document = """
            persons: [ { displayName: Ada, email: ada@example.test } ]
            themes: [ { name: Ops } ]
            agents:
              - { externalKey: good-agent, name: Good, sponsorEmail: ada@example.test, riskTier: 1, theme: Ops }
              - { externalKey: bad-agent, name: Bad, sponsorEmail: nobody@example.test, riskTier: 1, theme: Ops }
            """;

        var response = await editor.ImportAsync(document);
        var result = await response.ReadAsync<ImportResult>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(result.Errors, e => e.StartsWith("agents[1] (bad-agent)"));
        Assert.Empty(await editor.SendOkAsync<List<AgentResponse>>(HttpMethod.Get, "/v1/agents"));
        Assert.DoesNotContain(await editor.SendOkAsync<List<Contracts.People.PersonResponse>>(HttpMethod.Get, "/v1/persons"), p => p.Email == "ada@example.test");
    }

    /// <summary>Malformed documents are a 400, not a 500.</summary>
    [Fact]
    public async Task Import_MalformedDocument_IsBadRequest()
    {
        var response = await As(TestUsers.Editor).ImportAsync("agents: [ { externalKey: x, unknownField: 1 } ]");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>The summary rolls themes up the hierarchy and counts agents per sensitive category.</summary>
    [Fact]
    public async Task Summary_ReportsCategoriesAndThemeRollups()
    {
        await CatalogSampleConnectorsAsync();
        await As(TestUsers.Editor).ImportAsync(SampleDocument);

        var summary = await As(TestUsers.Reader).SendOkAsync<SummaryReport>(HttpMethod.Get, "/v1/reports/summary");

        Assert.Equal(2, summary.TotalAgents);
        Assert.Equal(1, summary.RegulatedDataAgents);
        Assert.Equal(1, summary.BySensitiveCategory.Single(c => c.Key == "phi").Count);
        Assert.Equal(2, summary.ByLifecycleState.Single(c => c.Key == "draft").Count);
        var claims = summary.ByTheme.Single(t => t.Name == "Claims");
        Assert.Equal(0, claims.DirectCount);
        Assert.Equal(1, claims.RolledUpCount);
        Assert.Equal(new[] { "hipaa" }, summary.ActiveProfiles);
    }

    /// <summary>The completeness report lists exactly what blocks each agent's next transition.</summary>
    [Fact]
    public async Task Completeness_ListsBlockers()
    {
        await CatalogSampleConnectorsAsync();
        await As(TestUsers.Editor).ImportAsync(SampleDocument);

        var report = await As(TestUsers.Reader).SendOkAsync<CompletenessReport>(HttpMethod.Get, "/v1/reports/completeness");

        Assert.Equal(2, report.TotalAgents);
        Assert.All(report.Agents, a => Assert.Contains(a.Blockers, b => b.Code == "risk.assessment_missing"));
    }

    /// <summary>
    /// Registers the catalog server the sample's low-code agent connects to: enterprise agents may use catalog
    /// connectors only (class-limits), so the catalog is applied before agents, as the pipeline does.
    /// </summary>
    private async Task CatalogSampleConnectorsAsync()
    {
        var owner = await Scenario.PersonAsync("formulary-owner@example.test");
        await As(TestUsers.Pipeline).SendOkAsync<Contracts.Catalog.McpServerResponse>(HttpMethod.Put, "/v1/catalog/servers/formulary-mcp", ScenarioBuilder.ServerRequest(owner.Id));
    }
}
