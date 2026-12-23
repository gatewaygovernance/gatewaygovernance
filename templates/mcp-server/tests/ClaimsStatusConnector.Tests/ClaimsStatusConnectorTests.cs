using System.Net;
using System.Text.Json;
using McpServer.Sdk.Conformance;
using McpServer.Sdk.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Platform.Audit;

namespace ClaimsStatusConnector.Tests;

/// <summary>
/// The connector's release gate. These pass on a fresh clone with no code changes (MS-F01) and keep passing only while
/// the connector stays on the scaffold: no own authentication, no database or cache, a manifest that matches the code,
/// and every tool verifiable through the production path (MS-F10, MS-08, MS-I06).
/// </summary>
public sealed class ClaimsStatusConnectorTests : IDisposable
{
    private const string Staff = "pharmacy_user";
    private const string Member = "member";

    private readonly Host _host = new();

    /// <summary>The connector does not replace or bypass an SDK primitive.</summary>
    [Fact]
    public void Connector_ConformsToTheScaffold() =>
        Assert.Empty(ConnectorConformance.Check(typeof(Program).Assembly, _host.Catalog));

    /// <summary>The committed registration matches the code; regenerate it with <c>--write-manifest</c>.</summary>
    [Fact]
    public void Manifest_MatchesTheCode() =>
        Assert.Null(_host.ManifestDrift(Path.Combine(AppContext.BaseDirectory, "server.yaml")));

    /// <summary>Every declared tool runs through the production path with its example (MS-I06).</summary>
    [Fact]
    public async Task EveryTool_PassesContractVerification()
    {
        _host.Contract(new Dictionary<string, string> { [Staff] = "internal" });
        await using var client = await _host.ConnectAsync(Staff);

        var results = await ContractVerifier.VerifyAsync(client, _host.Catalog);

        Assert.All(results, r => Assert.True(r.Passed, $"{r.Tool}: {r.Problem}"));
    }

    /// <summary>Each persona receives only the fields its contract allows (MS-04).</summary>
    [Fact]
    public async Task Results_AreProjectedPerPersona()
    {
        _host.Contract(new Dictionary<string, string> { [Staff] = "internal", [Member] = "external" });

        var staff = await StatusAsync(Staff);
        var member = await StatusAsync(Member);

        Assert.True(staff.TryGetProperty("adjudicatorNote", out _));
        Assert.True(staff.TryGetProperty("amountPaid", out _));
        Assert.False(member.TryGetProperty("adjudicatorNote", out _));
        Assert.False(member.TryGetProperty("amountPaid", out _));
        Assert.Equal("paid", member.GetProperty("status").GetString());
    }

    /// <summary>A call that does not come through the gateway is refused (MS-05).</summary>
    [Fact]
    public async Task DirectCalls_AreRefused()
    {
        _host.Contract(new Dictionary<string, string> { [Staff] = "internal" });
        _host.ThroughGateway = false;

        var response = await _host.CreateClient().PostAsync("/mcp", new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("gateway_channel_required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Audit records who called which tool on which data, never the claim itself (MS-07).</summary>
    [Fact]
    public async Task Calls_AreAuditedWithoutContent()
    {
        _host.Contract(new Dictionary<string, string> { [Staff] = "internal" });
        await StatusAsync(Staff);

        var audit = await AuditAsync();

        Assert.Equal((AuditDecisions.Allow, "claim_status", Staff), (audit.Decision, audit.Tool, audit.Persona));
        Assert.Equal(["claims", "demographics"], audit.DataClasses);
        Assert.DoesNotContain("Rx override", JsonSerializer.Serialize(audit), StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public void Dispose() => _host.Dispose();

    /// <summary>
    /// Calls <c>claim_status</c> as a persona and returns the structured result.
    /// </summary>
    private async Task<JsonElement> StatusAsync(string persona)
    {
        await using var client = await _host.ConnectAsync(persona);
        var result = await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });
        return Assert.NotNull(result.StructuredContent).Clone();
    }

    /// <summary>
    /// Waits for the tool call's audit event.
    /// </summary>
    private async Task<AuditEvent> AuditAsync()
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (_host.Audit.LastOrDefault(e => e.Tool is not null) is { } found) return found;
            await Task.Delay(20);
        }

        throw new TimeoutException("No audit event was delivered.");
    }

    /// <summary>
    /// The connector with a stub claims system.
    /// </summary>
    private sealed class Host : ConnectorTestHost<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
                services.AddHttpClient<Upstream.ClaimsApi>().ConfigurePrimaryHttpMessageHandler(() => new ClaimsSystem()));
        }
    }

    /// <summary>
    /// A stub claims system.
    /// </summary>
    private sealed class ClaimsSystem : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"claimId":"CLM00012345","status":"paid","amountBilled":42.10,"amountPaid":30.00,"adjudicatorNote":"Rx override approved","memberName":"Pat Member"}""",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            });
    }
}
