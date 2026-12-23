using Gateway.Core.Inspection;
using Gateway.Inspection;

namespace Gateway.UnitTests.Inspection;

/// <summary>
/// ADR-0015 slice 3: inspection floors by tier and persona are cumulative, suppressions clear only what they cover and
/// only while active, and both are validated at startup.
/// </summary>
public sealed class InspectionPolicyTests
{
    private static readonly DateOnly Today = new(2026, 11, 6);

    /// <summary>Rows apply at and above their tier, persona rows only to that persona, and the strictest wins.</summary>
    [Fact]
    public void Floor_IsCumulativeAndStrictest()
    {
        InspectionPolicyRule[] rules =
        [
            new() { Tier = 3, Mode = InspectionMode.Redact },
            new() { Tier = 4, Mode = InspectionMode.Block },
            new() { Tier = 2, Persona = "member", Mode = InspectionMode.Redact },
        ];

        Assert.Null(InspectionPolicy.Floor(rules, 1, "member"));
        Assert.Equal(InspectionMode.Redact, InspectionPolicy.Floor(rules, 2, "member"));
        Assert.Null(InspectionPolicy.Floor(rules, 2, "pharmacist"));
        Assert.Equal(InspectionMode.Block, InspectionPolicy.Floor(rules, 4, null));
        Assert.Null(InspectionPolicy.Floor(rules, null, "member"));
    }

    /// <summary>An active suppression clears its kind on its server and tool; expired ones and injection blocks are kept.</summary>
    [Fact]
    public void Suppress_RespectsScopeAndExpiry()
    {
        InspectionFinding[] findings =
        [
            new("health-record", "member-id", 0, 0, 5, ["eligibility"], InspectionMode.Block),
            new("common-pii", "email", 0, 6, 5, ["demographics"], InspectionMode.Flag),
            new("prompt-injection", "member-id", 0, 0, 5, [], InspectionMode.Block),
        ];
        SuppressionOptions[] suppressions =
        [
            Suppression("member-id", "claims-mcp", "claims_lookup", Today),
            Suppression("email", "claims-mcp", null, Today.AddDays(-1)),
        ];

        var result = InspectionPolicy.Suppress(findings, suppressions, "claims-mcp", "claims_lookup", Today);
        var otherTool = InspectionPolicy.Suppress(findings, suppressions, "claims-mcp", "member_profile", Today);

        Assert.Equal([null, InspectionMode.Flag, InspectionMode.Block], result.Select(f => f.Violation));
        Assert.Equal(InspectionMode.Block, otherTool[0].Violation);
    }

    /// <summary>Bad tiers, incomplete suppressions and suppressions past 180 days fail validation.</summary>
    [Fact]
    public void Validator_RefusesBadSettings()
    {
        var validator = new InspectionPolicyValidator(new FixedClock(new DateTimeOffset(2026, 11, 6, 0, 0, 0, TimeSpan.Zero)));
        var options = new InspectionOptions
        {
            Policy = [new InspectionPolicyRule { Tier = 5, Mode = InspectionMode.Block }],
            Suppressions = [Suppression("email", "claims-mcp", null, Today.AddDays(200)), Suppression("email", "claims-mcp", null, Today)],
        };
        options.Suppressions[1].Owner = string.Empty;

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Equal(3, result.Failures!.Count());
        Assert.True(validator.Validate(null, new InspectionOptions()).Succeeded);
    }

    /// <summary>Expired suppressions and those expiring within the notice period are reported; the rest are not.</summary>
    [Fact]
    public void ExpiringSuppressions_AreReported()
    {
        var options = new InspectionOptions
        {
            Suppressions =
            [
                Suppression("email", "claims-mcp", "claims_lookup", Today.AddDays(-1)),
                Suppression("phone", "claims-mcp", null, Today.AddDays(3)),
                Suppression("member-id", "claims-mcp", null, Today.AddDays(90)),
            ],
        };

        var warnings = new SuppressionExpiryWarnings(Microsoft.Extensions.Options.Options.Create(options))
            .Warnings(new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero)).ToList();

        Assert.Equal(2, warnings.Count);
        Assert.Contains("SUP-email (email on claims-mcp/claims_lookup, owner owner@example.test) expired on 2026-11-05", warnings[0], StringComparison.Ordinal);
        Assert.Contains("SUP-phone", warnings[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// Builds a suppression.
    /// </summary>
    private static SuppressionOptions Suppression(string kind, string server, string? tool, DateOnly expires) => new()
    {
        Id = $"SUP-{kind}",
        Kind = kind,
        Server = server,
        Tool = tool,
        Owner = "owner@example.test",
        Reason = "Synthetic test identifiers.",
        Expires = expires,
    };

    /// <summary>
    /// A clock fixed at one instant.
    /// </summary>
    /// <param name="now">The instant.</param>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => now;
    }
}
