using System.Globalization;
using Registry.Domain.Catalog;
using Registry.Infrastructure.Serialization;

namespace Registry.Infrastructure.Catalog;

/// <summary>
/// Catalog settings (<c>Catalog</c> section) for ADR-0013.
/// </summary>
public sealed class CatalogOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Catalog";

    /// <summary>Path of the approved-stack policy; unset means no policy, and servers are reported as unevaluated.</summary>
    public string? ApprovedStackPath { get; set; }

    /// <summary>Manifest attestation settings.</summary>
    public AttestationSettings Attestation { get; set; } = new();

    /// <summary>
    /// Manifest attestation settings (manifest-signature).
    /// </summary>
    public sealed class AttestationSettings
    {
        /// <summary>Trusted signing keys: key id to a PEM file holding the public key.</summary>
        public Dictionary<string, string> TrustedKeys { get; set; } = [];
    }
}

/// <summary>
/// The approved-stack policy loaded at startup.
/// </summary>
/// <param name="Policy">The policy, or <c>null</c> when none is configured.</param>
public sealed record ApprovedStackSource(ApprovedStackPolicy? Policy);

/// <summary>
/// Loads the approved-stack policy once at startup. A configured path that is missing or invalid fails startup, so a
/// broken policy cannot silently admit every server.
/// </summary>
public static class ApprovedStackLoader
{
    /// <summary>
    /// Loads the policy.
    /// </summary>
    /// <param name="path">Policy path, or <c>null</c> for none.</param>
    /// <returns>The policy, or <c>null</c> when none is configured.</returns>
    /// <exception cref="InvalidDataException">When the file is missing or invalid.</exception>
    public static ApprovedStackPolicy? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!File.Exists(path)) throw new InvalidDataException($"The approved-stack policy '{path}' does not exist.");

        var document = YamlReader.Deserialize<ApprovedStackDocument>(File.ReadAllText(path));
        var policy = new ApprovedStackPolicy(
            Day(document.EffectiveFrom, "effectiveFrom") ?? throw new InvalidDataException("The approved-stack policy needs effectiveFrom."),
            Day(document.LegacySunset, "legacySunset"),
            document.ProtocolVersions,
            document.Sdks.Select(s => new ApprovedSdk(s.Name, s.MinVersion, Day(s.SupportedUntil, $"sdks[{s.Name}].supportedUntil"))).ToList(),
            document.Scaffolds?.MinVersion,
            document.AgentSdks.Select(s => new ApprovedSdk(s.Name, s.MinVersion, Day(s.SupportedUntil, $"agentSdks[{s.Name}].supportedUntil"))).ToList(),
            document.Scaffolds?.Required ?? false);
        var errors = policy.Validate();
        return errors.Count == 0 ? policy : throw new InvalidDataException($"The approved-stack policy '{path}' is invalid: {string.Join(" ", errors)}");
    }

    /// <summary>
    /// Parses an ISO date.
    /// </summary>
    private static DateOnly? Day(string? text, string field) =>
        text is null ? null
        : DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
        : throw new InvalidDataException($"The approved-stack policy's {field} '{text}' is not a yyyy-MM-dd date.");
}

/// <summary>YAML shape of <c>config/approved-stack.yaml</c>.</summary>
internal sealed class ApprovedStackDocument
{
    /// <summary>The ADR date.</summary>
    public string? EffectiveFrom { get; set; }

    /// <summary>Last day legacy servers are admitted.</summary>
    public string? LegacySunset { get; set; }

    /// <summary>MCP revisions the gateways negotiate.</summary>
    public List<string> ProtocolVersions { get; set; } = [];

    /// <summary>Approved SDKs.</summary>
    public List<ApprovedSdkDocument> Sdks { get; set; } = [];

    /// <summary>Scaffold rule.</summary>
    public ScaffoldDocument? Scaffolds { get; set; }

    /// <summary>SDKs approved for agent runtimes (ADR-0016).</summary>
    public List<ApprovedSdkDocument> AgentSdks { get; set; } = [];
}

/// <summary>YAML shape of an approved SDK.</summary>
internal sealed class ApprovedSdkDocument
{
    /// <summary>SDK name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Lowest approved version.</summary>
    public string MinVersion { get; set; } = string.Empty;

    /// <summary>Last supported day.</summary>
    public string? SupportedUntil { get; set; }
}

/// <summary>YAML shape of the scaffold rule.</summary>
internal sealed class ScaffoldDocument
{
    /// <summary>Lowest approved scaffold version.</summary>
    public string? MinVersion { get; set; }

    /// <summary>Whether servers must declare a scaffold version.</summary>
    public bool Required { get; set; }
}
