using System.Text.Json.Nodes;
using Registry.Infrastructure.AuditPipeline;

namespace Registry.UnitTests.Audit;

/// <summary>
/// The production audit query (ADX): one query over the hot table and the immutable archive, with every filter passed as
/// a declared parameter so caller input never becomes KQL.
/// </summary>
public sealed class AdxQueryTests
{
    /// <summary>Filters travel as parameters; hostile input does not appear in the query text.</summary>
    [Fact]
    public void Filters_AreParameters()
    {
        const string hostile = "x\" | project secret | //";
        var query = new InvocationAuditQuery(Guid.NewGuid(), hostile, "human-1", "deny", DateTimeOffset.UtcNow.AddDays(-400), DateTimeOffset.UtcNow, 50, null);

        var body = AdxInvocationAuditStore.BuildRequest(query, new AdxOptions());
        var csl = body["csl"]!.GetValue<string>();
        var parameters = body["properties"]!["Parameters"]!.AsObject();

        Assert.DoesNotContain(hostile, csl, StringComparison.Ordinal);
        Assert.Equal(hostile, parameters["tool"]!.GetValue<string>());
        Assert.Equal("51", parameters["lim"]!.GetValue<string>());
        Assert.Contains("external_table(\"AuditArchive\")", csl, StringComparison.Ordinal);
        Assert.Contains("declare query_parameters(", csl, StringComparison.Ordinal);
    }

    /// <summary>Result rows are read back into audit events.</summary>
    [Fact]
    public void Rows_AreParsed()
    {
        var response = new JsonObject
        {
            ["Tables"] = new JsonArray(new JsonObject
            {
                ["Rows"] = new JsonArray(new JsonArray("""{"Source":"mcp-gateway","EventType":"mcp.request","Decision":"deny","Tool":"claims_lookup","Timestamp":"2026-10-03T12:00:00Z"}""")),
            }),
        };

        var auditEvent = Assert.Single(AdxInvocationAuditStore.ParseRows(response));

        Assert.Equal(("deny", "claims_lookup"), (auditEvent.Decision, auditEvent.Tool));
    }
}
