using System.Text.RegularExpressions;
using Platform.Security.Manifests;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Catalog;

/// <summary>
/// A registered prompt. A prompt is text the agent's model reads as instructions, so it is pinned exactly like a tool
/// (name, description and arguments hashed) and granted per persona and data class.
/// </summary>
public sealed partial class McpPrompt : ICatalogCapability
{
    /// <summary>Required by EF Core for materialization.</summary>
    private McpPrompt()
    {
    }

    /// <inheritdoc />
    public CapabilityKind Kind => CapabilityKind.Prompt;

    /// <summary>Prompt name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Description.</summary>
    public string? Description { get; private set; }

    /// <summary>Arguments, in declared order (all string-valued, per MCP).</summary>
    public List<McpPromptArgument> Arguments { get; private set; } = [];

    /// <summary>Data classes, sorted.</summary>
    public List<string> DataClasses { get; private set; } = [];

    /// <summary>Minimum scope for token exchange.</summary>
    public string? RequiredScope { get; private set; }

    /// <summary>Inspection mode override.</summary>
    public InspectionMode? InspectionMode { get; private set; }

    /// <summary>Attestation state.</summary>
    public ToolAttestationStatus AttestationStatus { get; private set; }

    /// <summary>SHA-256 of the canonical (name, description, arguments).</summary>
    public string ManifestHash { get; private set; } = string.Empty;

    /// <inheritdoc />
    IReadOnlyList<string> ICatalogCapability.DataClasses => DataClasses;

    /// <summary>
    /// Validates a prompt declaration and creates the registered prompt.
    /// </summary>
    /// <param name="definition">Declared prompt.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>The registered prompt.</returns>
    /// <exception cref="DomainRuleException">When the name, arguments or data classes are invalid.</exception>
    public static McpPrompt From(PromptDefinition definition, ComplianceContext compliance)
    {
        var name = CapabilityRules.Name(CapabilityKind.Prompt, definition.Name);
        var arguments = definition.Arguments.Select(a => new McpPromptArgument(
            ArgumentPattern().IsMatch(a.Name.Trim())
                ? a.Name.Trim()
                : throw new DomainRuleException("catalog.prompt_argument_invalid", $"Prompt '{name}' argument '{a.Name}' must match {ArgumentPattern()}."),
            Guard.Optional(a.Description),
            a.Required)).ToList();
        var duplicate = arguments.GroupBy(a => a.Name).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new DomainRuleException("catalog.prompt_argument_invalid", $"Prompt '{name}' declares argument '{duplicate.Key}' more than once.");
        }

        var description = Guard.Optional(definition.Description);
        return new McpPrompt
        {
            Name = name,
            Description = description,
            Arguments = arguments,
            DataClasses = CapabilityRules.DataClasses(name, definition.DataClasses, compliance),
            RequiredScope = Guard.Optional(definition.RequiredScope),
            InspectionMode = definition.InspectionMode,
            AttestationStatus = definition.AttestationStatus,
            ManifestHash = PromptManifestHash.Compute(name, description, arguments.Select(a => new PromptArgumentManifest(a.Name, a.Description, a.Required))),
        };
    }

    /// <inheritdoc />
    bool ICatalogCapability.WithdrawAttestation()
    {
        if (AttestationStatus != ToolAttestationStatus.Attested) return false;
        AttestationStatus = ToolAttestationStatus.Pending;
        return true;
    }

    /// <summary>Prompt argument names: 1-64 letters, digits, underscore, hyphen or dot.</summary>
    [GeneratedRegex("^[A-Za-z0-9_.-]{1,64}$")]
    private static partial Regex ArgumentPattern();
}

/// <summary>
/// A declared prompt argument.
/// </summary>
/// <param name="Name">Argument name.</param>
/// <param name="Description">Description.</param>
/// <param name="Required">Whether the argument is required.</param>
public sealed record McpPromptArgument(string Name, string? Description, bool Required);
