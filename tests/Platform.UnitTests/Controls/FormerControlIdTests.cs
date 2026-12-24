using Platform.Controls.Loading;
using Platform.Controls.Model;
using static Platform.UnitTests.Controls.ControlsHarness;

namespace Platform.UnitTests.Controls;

/// <summary>
/// Control ids from before ADR-0029 keep working for one release, with a warning, and never drop a requirement.
/// </summary>
public sealed class FormerControlIdTests
{
    /// <summary>Former ids in a controls file apply to the control's current key and are reported.</summary>
    [Fact]
    public void ControlsFile_AcceptsFormerIds()
    {
        var result = Build(
            "component: test\ncontrols:\n  EB-02: { mode: enforce, settings: { limit: 3 } }\noverrides:\n  providers:\n    saml:\n      EB-02: { mode: off, notApplicable: no scopes }");

        var set = result.Set!;
        Assert.Equal(3, set.SettingsFor<TestSettings>("token-scopes")!.Limit);
        Assert.Equal(ControlMode.Off, set.ModeFor("token-scopes", ControlTarget.Provider("saml")));
        Assert.Contains("controls: control id 'EB-02' is deprecated; use 'token-scopes'.", result.Warnings);
        Assert.Contains("overrides.providers.saml: control id 'EB-02' is deprecated; use 'token-scopes'.", result.Warnings);
    }

    /// <summary>A control listed under both ids is an error, because one entry would be ignored.</summary>
    [Fact]
    public void ControlsFile_RejectsBothIds()
    {
        var result = Build("component: test\ncontrols:\n  EB-02: { mode: enforce }\n  token-scopes: { mode: enforce }");

        Assert.Contains(result.Errors, e => e.StartsWith("controls.token-scopes: the control is listed more than once", StringComparison.Ordinal));
    }

    /// <summary>A profile that still uses former ids requires the same controls, strictest wins, and is reported.</summary>
    [Fact]
    public void Profile_AcceptsFormerIds()
    {
        var rules = Profiles(("p", """
            id: p
            requiredControls:
              - { control: EB-02, minimumMode: enforce, exceptionsAllowed: false }
              - { control: token-scopes, minimumMode: audit, exceptionsAllowed: true }
            tierControls:
              - { tier: 3, floors: { MG-02: enforce } }
            controlCitations:
              MG-07: ["x"]
            """));

        Assert.Equal(new RequiredControl("token-scopes", ControlMode.Enforce, false), rules.For("token-scopes"));
        Assert.Equal(3, rules.Warnings.Count);
        Assert.Contains("Profile 'p' tierControls: control id 'MG-02' is deprecated; use 'contract-authorization'.", rules.Warnings);
        Assert.Contains("Profile 'p' controlCitations: control id 'MG-07' is deprecated; use 'call-audit'.", rules.Warnings);
        Assert.Contains(Build("component: test\ncontrols:\n  token-scopes: { mode: audit }", profiles: rules).Errors, e => e.Contains("token-scopes", StringComparison.Ordinal));
    }

    /// <summary>A required control no component knows is an error, not silence.</summary>
    [Fact]
    public void Profile_RejectsUnknownControl()
    {
        var directory = Directory.CreateTempSubdirectory("controls-profiles-");
        File.WriteAllText(Path.Combine(directory.FullName, "p.yaml"), "id: p\nrequiredControls:\n  - { control: token-scope }");
        var errors = new List<string>();

        ProfileControlRules.Load(directory.FullName, ["p"], errors);

        Assert.Contains("'token-scope' is not a known control", Assert.Single(errors), StringComparison.Ordinal);
        directory.Delete(recursive: true);
    }

    /// <summary>The report carries the control's NIST references.</summary>
    [Fact]
    public void Report_ShowsNistReferences()
    {
        var control = Build(null).Set!.Report().Controls.Single(c => c.Id == "token-scopes");

        Assert.Equal(["AC-3", "AC-6", "IA-13(3)"], control.References);
        Assert.Equal("partial", control.ReferenceFit);
    }
}
