using Microsoft.Extensions.Configuration;
using Platform.Controls;
using Platform.Controls.Loading;
using Platform.Controls.Model;

namespace Platform.UnitTests.Controls;

/// <summary>
/// A settable clock for exception expiry tests.
/// </summary>
/// <param name="now">Initial time.</param>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// Builds controls from YAML text against a small set of test definitions.
/// </summary>
public static class ControlsHarness
{
    /// <summary>Validation time used by every test.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A control overridable per provider, supporting audit, with settings.</summary>
    public static readonly ControlDefinition Scopes = new("token-scopes", "Token scopes", SupportsAudit: true, [ControlTargetKinds.Providers]) { SettingsType = typeof(TestSettings) };

    /// <summary>A component-wide control without audit support.</summary>
    public static readonly ControlDefinition ClassRule = new("agent-class", "Agent class", SupportsAudit: false, []);

    /// <summary>
    /// Validates YAML for component <c>test</c>.
    /// </summary>
    /// <param name="yaml">Controls file text, or <c>null</c> for no file.</param>
    /// <param name="development">Whether the host runs in Development.</param>
    /// <param name="profiles">Profile rules.</param>
    /// <param name="settings">Application configuration for legacy settings.</param>
    /// <param name="clock">Clock for the resolved set.</param>
    /// <param name="definitions">Definitions (defaults to <see cref="Scopes"/> and <see cref="ClassRule"/>).</param>
    /// <returns>The validation outcome.</returns>
    public static ControlsValidation Build(
        string? yaml,
        bool development = false,
        ProfileControlRules? profiles = null,
        IDictionary<string, string?>? settings = null,
        TimeProvider? clock = null,
        IReadOnlyList<ControlDefinition>? definitions = null)
    {
        var file = yaml is null ? null : new ControlsFile("test.yaml", ControlsFile.Parse(yaml, "test.yaml"), "hash");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        var input = new ControlsInput(
            "test", "1.0", development ? "Development" : "Production", development, definitions ?? [Scopes, ClassRule], file, configuration,
            profiles ?? ProfileControlRules.None, 90, Now);
        return ControlSetBuilder.Build(input, clock ?? new TestClock(Now));
    }

    /// <summary>
    /// Writes profile files and loads their control rules.
    /// </summary>
    /// <param name="profiles">Profile id and YAML text.</param>
    /// <returns>The composed rules.</returns>
    public static ProfileControlRules Profiles(params (string Id, string Yaml)[] profiles)
    {
        var directory = Directory.CreateTempSubdirectory("controls-profiles-").FullName;
        foreach (var (id, yaml) in profiles) File.WriteAllText(Path.Combine(directory, $"{id}.yaml"), yaml);
        var errors = new List<string>();
        var rules = ProfileControlRules.Load(directory, profiles.Select(p => p.Id).ToList(), errors);
        Assert.Empty(errors);
        Directory.Delete(directory, recursive: true);
        return rules;
    }
}

/// <summary>
/// Settings type for <see cref="ControlsHarness.Scopes"/>.
/// </summary>
public sealed class TestSettings : IValidatedSettings
{
    /// <summary>A list setting.</summary>
    public List<string> Packs { get; set; } = [];

    /// <summary>A scalar setting; negative values fail validation.</summary>
    public int Limit { get; set; }

    /// <inheritdoc />
    public IEnumerable<string> Validate()
    {
        if (Limit < 0) yield return "limit must not be negative.";
    }
}
