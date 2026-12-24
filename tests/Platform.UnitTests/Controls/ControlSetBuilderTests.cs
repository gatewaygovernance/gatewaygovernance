using Microsoft.Extensions.Configuration;
using Platform.Controls;
using Platform.Controls.Loading;
using Platform.Controls.Model;
using static Platform.UnitTests.Controls.ControlsHarness;

namespace Platform.UnitTests.Controls;

/// <summary>
/// ADR-0011 validation: secure defaults, strict files, exceptions, not-applicable, profile minimums, Development
/// relaxation and deprecated settings.
/// </summary>
public sealed class ControlSetBuilderTests
{
    /// <summary>Without a file every control runs at its default, enforce.</summary>
    [Fact]
    public void NoFile_EverythingEnforced()
    {
        var set = Build(null).Set!;

        Assert.Equal(ControlMode.Enforce, set.ModeFor("token-scopes"));
        Assert.Equal(ControlMode.Enforce, set.ModeFor("agent-class"));
        Assert.All(set.Report().Controls, c => Assert.Equal(("enforce", "default"), (c.Mode, c.Source)));
    }

    /// <summary>Unknown ids, target kinds, settings and modes, a wrong component and unsupported audit are all errors.</summary>
    [Fact]
    public void Mistakes_AreErrors()
    {
        var result = Build("""
            component: other
            controls:
              EB-99: { mode: enforce }
              token-scopes:
                mode: strict
                settings: { colour: blue }
              agent-class: { mode: audit }
            overrides:
              agents:
                a1:
                  token-scopes: { mode: enforce }
            """);

        Assert.Null(result.Set);
        Assert.Contains(result.Errors, e => e.Contains("component 'other'", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.StartsWith("controls.EB-99: unknown control", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Contains("mode 'strict'", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.StartsWith("controls.token-scopes.settings:", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Contains("agent-class does not support audit", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Contains("cannot be overridden for 'agents'", StringComparison.Ordinal));
    }

    /// <summary>An unknown top-level key fails parsing rather than being ignored.</summary>
    [Fact]
    public void UnknownKey_FailsParsing() =>
        Assert.Throws<ControlsConfigurationException>(() => Build("component: test\ncontrol:\n  token-scopes: { mode: off }"));

    /// <summary>Lowering needs an exception outside Development; in Development it is a warning.</summary>
    [Fact]
    public void Lowering_NeedsException_ExceptInDevelopment()
    {
        const string yaml = "component: test\ncontrols:\n  token-scopes: { mode: audit }";

        Assert.Contains(Build(yaml).Errors, e => e.Contains("needs an exception", StringComparison.Ordinal));
        var development = Build(yaml, development: true);
        Assert.Equal(ControlMode.Audit, development.Set!.ModeFor("token-scopes"));
        Assert.Contains(development.Warnings, w => w.Contains("Development only", StringComparison.Ordinal));
    }

    /// <summary>Exceptions must be unexpired and within the limit, which a profile can lower; one expiring soon warns.</summary>
    /// <param name="expires">Exception expiry.</param>
    /// <param name="expected">Expected error or warning fragment.</param>
    [Theory]
    [InlineData("2026-11-04", "expired on 2026-11-04")]
    [InlineData("2027-03-01", "beyond the 90-day limit")]
    [InlineData("2026-11-10", "expires on 2026-11-10")]
    public void Exception_IsChecked(string expires, string expected)
    {
        var result = Build($"component: test\ncontrols:\n  token-scopes: {{ mode: off, exception: {{ id: EXC-1, expires: {expires} }} }}");

        Assert.Contains(result.Errors.Concat(result.Warnings), m => m.Contains(expected, StringComparison.Ordinal));
    }

    /// <summary>A profile's maxExceptionDays lowers the platform limit.</summary>
    [Fact]
    public void Profile_LowersExceptionLimit()
    {
        var profiles = Profiles(("strict", "id: strict\nmaxExceptionDays: 30"), ("lenient", "id: lenient\nmaxExceptionDays: 60"));

        var result = Build("component: test\ncontrols:\n  token-scopes: { mode: off, exception: { id: EXC-1, expires: 2026-12-31 } }", profiles: profiles);

        Assert.Contains(result.Errors, e => e.Contains("beyond the 30-day limit", StringComparison.Ordinal));
    }

    /// <summary>notApplicable turns a control off permanently, needs mode off, and is reported.</summary>
    [Fact]
    public void NotApplicable_IsPermanentOff()
    {
        var set = Build("""
            component: test
            overrides:
              providers:
                legacy-saml:
                  token-scopes: { mode: off, notApplicable: SAML assertions carry no scopes }
            """).Set!;

        Assert.Equal(ControlMode.Off, set.ModeFor("token-scopes", ControlTarget.Provider("legacy-saml")));
        Assert.Equal(ControlMode.Enforce, set.ModeFor("token-scopes", ControlTarget.Provider("other")));
        Assert.Equal("SAML assertions carry no scopes", Assert.Single(set.Report().Controls.Single(c => c.Id == "token-scopes").Overrides).NotApplicable);
        Assert.Contains(Build("component: test\ncontrols:\n  token-scopes: { mode: audit, notApplicable: x }").Errors, e => e.Contains("notApplicable needs mode off", StringComparison.Ordinal));
    }

    /// <summary>A profile minimum refuses not-applicable and, when exceptions are not allowed, exceptions too.</summary>
    [Fact]
    public void ProfileMinimum_IsEnforced()
    {
        var locked = Profiles(("locked", "id: locked\nrequiredControls:\n  - { control: token-scopes, minimumMode: enforce, exceptionsAllowed: false }"));
        var flexible = Profiles(("flexible", "id: flexible\nrequiredControls:\n  - { control: token-scopes, minimumMode: enforce, exceptionsAllowed: true }"));
        const string withException = "component: test\ncontrols:\n  token-scopes: { mode: audit, exception: { id: EXC-1, expires: 2026-12-31 } }";
        const string notApplicable = "component: test\ncontrols:\n  token-scopes: { mode: off, notApplicable: n/a }";

        Assert.Contains(Build(withException, profiles: locked).Errors, e => e.Contains("with no exceptions", StringComparison.Ordinal));
        Assert.NotNull(Build(withException, profiles: flexible).Set);
        Assert.Contains(Build(notApplicable, profiles: flexible).Errors, e => e.Contains("unless an exception is given", StringComparison.Ordinal));
        Assert.NotNull(Build(withException, development: true, profiles: locked).Set);
    }

    /// <summary>Profiles compose strictest-wins.</summary>
    [Fact]
    public void Profiles_ComposeStrictestWins()
    {
        var rules = Profiles(
            ("a", "id: a\nrequiredControls:\n  - { control: token-scopes, minimumMode: audit, exceptionsAllowed: true }"),
            ("b", "id: b\nrequiredControls:\n  - { control: token-scopes, minimumMode: enforce, exceptionsAllowed: false }"));

        Assert.Equal(new RequiredControl("token-scopes", ControlMode.Enforce, false), rules.For("token-scopes"));
    }

    /// <summary>An override lowers only its target; an expired exception returns it to the component mode at runtime.</summary>
    [Fact]
    public void ExpiredException_ReturnsToStricterMode()
    {
        var clock = new TestClock(Now);
        var set = Build("""
            component: test
            overrides:
              providers:
                p1:
                  token-scopes: { mode: off, exception: { id: EXC-1, expires: 2026-11-30 } }
            """, clock: clock).Set!;
        var target = ControlTarget.Provider("p1");

        Assert.Equal(ControlMode.Off, set.ModeFor("token-scopes", target));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), set.NextChangeAfter(Now));

        clock.Advance(TimeSpan.FromDays(26));
        Assert.Equal(ControlMode.Enforce, set.ModeFor("token-scopes", target));
        Assert.Null(set.NextChangeAfter(clock.GetUtcNow()));
    }

    /// <summary>Settings bind to the control's settings type.</summary>
    [Fact]
    public void Settings_Bind()
    {
        var set = Build("component: test\ncontrols:\n  token-scopes:\n    settings:\n      packs: [a, b]\n      limit: 3").Set!;

        var settings = set.SettingsFor<TestSettings>("token-scopes")!;
        Assert.Equal(["a", "b"], settings.Packs);
        Assert.Equal(3, settings.Limit);
        Assert.Null(set.SettingsFor<TestSettings>("agent-class"));
    }

    /// <summary>Settings that fail their own validation make the file invalid.</summary>
    [Fact]
    public void Settings_ThatFailValidation_AreErrors()
    {
        var result = Build("component: test\ncontrols:\n  token-scopes:\n    settings:\n      limit: -1");

        Assert.Null(result.Set);
        Assert.Contains("controls.token-scopes.settings: limit must not be negative.", result.Errors);
    }

    /// <summary>A deprecated setting still applies with a warning; the controls file wins over it.</summary>
    [Fact]
    public void LegacySetting_AppliesWithWarning_FileWins()
    {
        var definition = Scopes with { Legacy = c => c["Old:Enabled"] == "false" ? [new LegacyMode("Old:Enabled", ControlMode.Off)] : [] };
        var settings = new Dictionary<string, string?> { ["Old:Enabled"] = "false" };

        var legacy = Build(null, settings: settings, definitions: [definition]);
        Assert.Equal(ControlMode.Off, legacy.Set!.ModeFor("token-scopes"));
        Assert.Contains(legacy.Warnings, w => w.StartsWith("Old:Enabled is deprecated", StringComparison.Ordinal));
        Assert.Equal("legacy", legacy.Set.Report().Controls.Single().Source);

        var file = Build("component: test\ncontrols:\n  token-scopes: { mode: enforce }", settings: settings, definitions: [definition]);
        Assert.Equal(ControlMode.Enforce, file.Set!.ModeFor("token-scopes"));
    }

    /// <summary>A control that cannot be off refuses off, even with an exception.</summary>
    [Fact]
    public void NoOffControl_RefusesOff()
    {
        var definition = ClassRule with { Id = "contract-authorization", SupportsAudit = true, AllowsOff = false };

        var result = Build("component: test\ncontrols:\n  contract-authorization: { mode: off, exception: { id: EXC-1, expires: 2026-11-30 } }", definitions: [definition]);

        Assert.Contains(result.Errors, e => e.Contains("contract-authorization cannot be turned off", StringComparison.Ordinal));
    }

    /// <summary>allowPolicyOverrides is accepted only where supported; the deprecated switch sets it with a warning.</summary>
    [Fact]
    public void PolicyOverrides_AreOptIn()
    {
        var supported = Scopes with { SupportsPolicyOverrides = true, LegacyPolicyOverrides = c => c["Old:Shadow"] == "true" ? "Old:Shadow" : null };
        const string yaml = "component: test\ncontrols:\n  token-scopes: { allowPolicyOverrides: true }";

        Assert.True(Build(yaml, definitions: [supported]).Set!.AllowsPolicyOverrides("token-scopes"));
        Assert.Contains(Build(yaml).Errors, e => e.Contains("does not support allowPolicyOverrides", StringComparison.Ordinal));
        var legacy = Build(null, settings: new Dictionary<string, string?> { ["Old:Shadow"] = "true" }, definitions: [supported]);
        Assert.True(legacy.Set!.AllowsPolicyOverrides("token-scopes"));
        Assert.Contains(legacy.Warnings, w => w.StartsWith("Old:Shadow is deprecated", StringComparison.Ordinal));
        Assert.False(Build(null, definitions: [supported]).Set!.AllowsPolicyOverrides("token-scopes"));
    }

    /// <summary>With an approval source, an exception applies only once confirmed, and stops when no longer confirmed.</summary>
    [Fact]
    public void Exceptions_ApplyOnlyWhenConfirmed()
    {
        const string yaml = "component: test\noverrides:\n  providers:\n    p1:\n      token-scopes: { mode: off, exception: { id: EXC-1, expires: 2026-11-30 } }";
        var file = new ControlsFile("test.yaml", ControlsFile.Parse(yaml, "test.yaml"), "hash");
        var input = new ControlsInput("test", "1.0", "Production", false, [Scopes], file, new ConfigurationBuilder().Build(), ProfileControlRules.None, 90, Now, RequireConfirmation: true);
        var set = ControlSetBuilder.Build(input, new TestClock(Now)).Set!;
        var target = ControlTarget.Provider("p1");
        var claim = Assert.Single(set.ExceptionClaims());

        Assert.Equal(ControlMode.Enforce, set.ModeFor("token-scopes", target));
        Assert.False(set.Report().Controls.Single(c => c.Id == "token-scopes").Overrides.Single().Exception!.Confirmed);

        set.Confirm(new HashSet<ExceptionClaim> { claim });
        Assert.Equal(ControlMode.Off, set.ModeFor("token-scopes", target));
        Assert.Equal(new ExceptionClaim("test", "token-scopes", target, "EXC-1", new DateOnly(2026, 11, 30)), claim);

        set.Confirm(new HashSet<ExceptionClaim>());
        Assert.Equal(ControlMode.Enforce, set.ModeFor("token-scopes", target));
    }
}
