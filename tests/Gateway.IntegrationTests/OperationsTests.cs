using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Gateway.IntegrationTests;

/// <summary>
/// Operability (Phase 6): hardened response headers, readiness covering identity, state and drain, and the metrics the
/// dashboards and alerts are built on.
/// </summary>
public sealed class OperationsTests : GatewayTestBase
{
    /// <summary>
    /// The admin JWT scheme is never the default, so agent requests are not validated against the admin issuer and do
    /// not depend on the admin IdP.
    /// </summary>
    [Fact]
    public async Task AdminScheme_IsNotTheDefault()
    {
        var schemes = Gateway.Services.GetRequiredService<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>();

        Assert.Null(await schemes.GetDefaultAuthenticateSchemeAsync());
        Assert.NotNull(await schemes.GetSchemeAsync(global::Gateway.Admin.GatewayAdminServiceCollectionExtensions.Scheme));
    }

    /// <summary>Every response forbids caching and MIME sniffing and carries no server banner.</summary>
    [Fact]
    public async Task Responses_CarrySecurityHeaders()
    {
        var reply = await Gateway.Agent(AgentPrincipal).InitializeAsync();

        Assert.Equal("no-store", reply.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", string.Join(',', reply.Headers.GetValues("X-Content-Type-Options")));
        Assert.False(reply.Headers.Contains("Server"));
    }

    /// <summary>Readiness reports healthy with identity providers, state store, drain and audit checks.</summary>
    [Fact]
    public async Task Readiness_ReportsHealthy()
    {
        await Gateway.Agent(AgentPrincipal).InitializeAsync();

        var response = await Gateway.CreateClient().GetAsync("/readyz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Decisions and latency are recorded with method, decision and reason dimensions.</summary>
    [Fact]
    public async Task Decisions_AreMeasured()
    {
        var decisions = new ConcurrentQueue<(long Value, IReadOnlyDictionary<string, object?> Tags)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == GatewayTelemetry.SourceName && instrument.Name == "mcp_gateway.decisions") l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) => decisions.Enqueue((value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.Start();
        var client = await InitializedAgentAsync();

        await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });
        await client.CallToolAsync("not_a_tool", new JsonObject());

        Assert.Contains(decisions, d => (string?)d.Tags["method"] == "tools/call" && (string?)d.Tags["decision"] == "allow");
        Assert.Contains(decisions, d => (string?)d.Tags["decision"] == "deny" && (string?)d.Tags["reason"] == "tool_unknown");
    }
}
