using System.Reflection;
using System.Text.Json.Nodes;
using Gateway.Audit;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Errors;
using Gateway.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Identity;
using Platform.Observability;
using Platform.Policy;

namespace Gateway.UnitTests;

/// <summary>
/// ADR-0014: every reason has an error class, and subject pseudonyms are keyed and stable.
/// </summary>
public sealed class TelemetryContractTests
{
    /// <summary>Every published reason maps to one of the four classes (MS-F06).</summary>
    [Fact]
    public void EveryReason_HasAClass()
    {
        var reasons = typeof(GatewayReasons).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!).ToList();

        Assert.All(reasons, r => Assert.True(GatewayReasonClasses.IsMapped(r), $"{r} has no class"));
        Assert.All(reasons, r => Assert.Contains(GatewayReasonClasses.ClassOf(r), new[] { "authorization", "validation", "upstream", "rate_limit" }));
        Assert.Equal("internal", GatewayReasonClasses.ClassOf("something_new"));
    }

    /// <summary>Pseudonyms are stable per key and provider, absent without a key, and short keys are refused.</summary>
    [Fact]
    public void Pseudonyms_AreKeyed()
    {
        var a = Pseudonymizer(new string('a', 32));
        var b = Pseudonymizer(new string('b', 32));

        Assert.Equal(a.Pseudonym("idp", "alice"), a.Pseudonym("idp", "alice"));
        Assert.NotEqual(a.Pseudonym("idp", "alice"), b.Pseudonym("idp", "alice"));
        Assert.NotEqual(a.Pseudonym("idp", "alice"), a.Pseudonym("other", "alice"));
        Assert.Null(Pseudonymizer(null).Pseudonym("idp", "alice"));
        Assert.Throws<InvalidOperationException>(() => Pseudonymizer("short"));
    }

    /// <summary>
    /// Builds a pseudonymizer with a key.
    /// </summary>
    private static SubjectPseudonymizer Pseudonymizer(string? key) =>
        new(Options.Create(new TelemetryOptions { SubjectHmacKey = key }), NullLogger<SubjectPseudonymizer>.Instance);

    /// <summary>OB-O02: an allowed listing is kept only when the subject's persona is external.</summary>
    [Fact]
    public void ExternalPersonaCalls_AreAlwaysKept()
    {
        GatewayContext Context(string audience) => new(new DefaultHttpContext(), new JsonRpcRequest(JsonValue.Create(1), "tools/list", null), "trace")
        {
            Subject = new ValidatedIdentity("humans", TokenRole.Subject, "h-1", "https://humans.test", new Dictionary<string, object>(), DateTimeOffset.UtcNow.AddMinutes(5), "member"),
            Policy = TestPolicies.ClaimsAgent("spn-keep") with { Personas = [new PolicyPersonaDto("member", null, 1, null, audience)] },
        };
        var listing = new AuditEvent { Source = "mcp-gateway", EventType = "mcp.request", Decision = AuditDecisions.Allow, Method = "tools/list" };

        Assert.True(CallTelemetry.MustKeep(Context(PolicyPersonaDto.External), listing));
        Assert.False(CallTelemetry.MustKeep(Context(PolicyPersonaDto.Internal), listing));
        Assert.True(CallTelemetry.MustKeep(Context(PolicyPersonaDto.Internal), listing with { Method = "tools/call" }));
        Assert.True(CallTelemetry.MustKeep(Context(PolicyPersonaDto.Internal), listing with { Decision = "deny" }));
    }
}
