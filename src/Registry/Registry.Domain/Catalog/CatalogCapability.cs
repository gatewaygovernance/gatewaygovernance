using System.Text.RegularExpressions;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Catalog;

/// <summary>
/// Kinds of server capability the catalog governs.
/// </summary>
public enum CapabilityKind
{
    /// <summary>A tool.</summary>
    Tool,

    /// <summary>A prompt.</summary>
    Prompt,

    /// <summary>A resource or resource template.</summary>
    Resource,
}

/// <summary>
/// What every registered capability (tool, prompt, resource) carries for governance: a name, the data classes it
/// exposes, its attestation and the pinned manifest hash gateways compare against what the live server advertises.
/// </summary>
public interface ICatalogCapability
{
    /// <summary>Capability kind.</summary>
    CapabilityKind Kind { get; }

    /// <summary>Name on its server.</summary>
    string Name { get; }

    /// <summary>Data classes, sorted.</summary>
    IReadOnlyList<string> DataClasses { get; }

    /// <summary>Minimum exchange scope.</summary>
    string? RequiredScope { get; }

    /// <summary>Inspection mode override.</summary>
    InspectionMode? InspectionMode { get; }

    /// <summary>Attestation state.</summary>
    ToolAttestationStatus AttestationStatus { get; }

    /// <summary>Pinned manifest hash.</summary>
    string ManifestHash { get; }

    /// <summary>
    /// Withdraws an attested capability to pending (re-attestation required).
    /// </summary>
    /// <returns><c>true</c> when the status changed.</returns>
    internal bool WithdrawAttestation();
}

/// <summary>
/// Validation and derivation rules shared by every capability kind.
/// </summary>
public static partial class CapabilityRules
{
    /// <summary>
    /// Validates a capability name (1-128 letters, digits, underscore, hyphen or dot).
    /// </summary>
    /// <param name="kind">Capability kind (names the error code).</param>
    /// <param name="name">Name.</param>
    /// <returns>The trimmed name.</returns>
    /// <exception cref="DomainRuleException"><c>catalog.{kind}_name_invalid</c>.</exception>
    public static string Name(CapabilityKind kind, string name)
    {
        var label = Label(kind);
        var trimmed = Guard.NotBlank(name, $"{label}Name");
        return NamePattern().IsMatch(trimmed)
            ? trimmed
            : throw new DomainRuleException($"catalog.{label}_name_invalid", $"{Title(kind)} name '{trimmed}' must match {NamePattern()}.");
    }

    /// <summary>
    /// Normalizes data classes and requires each to be defined by the active profiles.
    /// </summary>
    /// <param name="name">Capability name (for messages).</param>
    /// <param name="dataClasses">Declared data classes.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>Sorted, distinct data classes.</returns>
    /// <exception cref="DomainRuleException"><c>compliance.unknown_data_class</c>.</exception>
    public static List<string> DataClasses(string name, IEnumerable<string> dataClasses, ComplianceContext compliance)
    {
        var normalized = TextSets.Normalize(dataClasses.ToList());
        var unknown = normalized.Where(c => !compliance.DataClasses.ContainsKey(c)).ToList();
        return unknown.Count == 0
            ? normalized
            : throw new DomainRuleException("compliance.unknown_data_class", $"'{name}' uses unknown data classes: {string.Join(", ", unknown)}.");
    }

    /// <summary>
    /// Returns the sensitive categories implied by a capability's data classes.
    /// </summary>
    /// <param name="capability">Capability.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>Distinct category ids.</returns>
    public static IReadOnlyList<string> SensitiveCategories(this ICatalogCapability capability, ComplianceContext compliance) =>
        capability.DataClasses
            .Select(c => compliance.DataClasses.TryGetValue(c, out var dataClass) ? dataClass.Category : null)
            .OfType<string>()
            .Distinct()
            .Order()
            .ToList();

    /// <summary>
    /// The capability's portion of the server audit snapshot.
    /// </summary>
    /// <param name="capability">Capability.</param>
    /// <returns>A serializable snapshot.</returns>
    public static object ToAuditSnapshot(this ICatalogCapability capability) => new
    {
        capability.Kind, capability.Name, capability.DataClasses, capability.RequiredScope, capability.InspectionMode, capability.AttestationStatus, capability.ManifestHash,
    };

    /// <summary>
    /// Lower-case label of a kind (<c>tool</c>, <c>prompt</c>, <c>resource</c>).
    /// </summary>
    /// <param name="kind">Kind.</param>
    /// <returns>The label.</returns>
    public static string Label(CapabilityKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>
    /// Capitalized label for messages.
    /// </summary>
    private static string Title(CapabilityKind kind) => kind.ToString();

    /// <summary>MCP capability names: 1-128 characters of letters, digits, underscore, hyphen and dot.</summary>
    [GeneratedRegex("^[A-Za-z0-9_.-]{1,128}$")]
    private static partial Regex NamePattern();
}
