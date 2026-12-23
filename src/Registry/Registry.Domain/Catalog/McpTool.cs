using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Security.Manifests;
using Platform.Security.Mcp;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Catalog;

/// <summary>
/// A registered tool, including the pinned manifest hash the gateway compares against what the live server advertises
/// (rug-pull detection, MG-F07).
/// </summary>
public sealed class McpTool : ICatalogCapability
{
    /// <summary>Required by EF Core for materialization.</summary>
    private McpTool()
    {
    }

    /// <inheritdoc />
    public CapabilityKind Kind => CapabilityKind.Tool;

    /// <summary>Tool name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Description.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>Canonical JSON input schema.</summary>
    public string InputSchema { get; private set; } = string.Empty;

    /// <summary>Canonical JSON output schema, if any.</summary>
    public string? OutputSchema { get; private set; }

    /// <summary>Data classes, sorted.</summary>
    public List<string> DataClasses { get; private set; } = [];

    /// <summary>Minimum scope for token exchange.</summary>
    public string? RequiredScope { get; private set; }

    /// <summary>Per-tool inspection mode; the gateway applies the stricter of this and the profile default.</summary>
    public InspectionMode? InspectionMode { get; private set; }

    /// <summary>Attestation state.</summary>
    public ToolAttestationStatus AttestationStatus { get; private set; }

    /// <summary>SHA-256 of the canonical (name, description, input schema, output schema).</summary>
    public string ManifestHash { get; private set; } = string.Empty;

    /// <summary>Data classes the tool creates or changes, sorted; a subset of <see cref="DataClasses"/>.</summary>
    public List<string> DataClassesWritten { get; private set; } = [];

    /// <summary>Whether the tool changes state; <c>null</c> when undeclared (counted as a non-idempotent write).</summary>
    public bool? Writes { get; private set; }

    /// <summary>Whether repeating a call has no further effect.</summary>
    public bool? Idempotent { get; private set; }

    /// <summary>Rate ceiling when a grant sets none.</summary>
    public int? DefaultCallsPerMinute { get; private set; }

    /// <summary>
    /// The strongest action the tool can take, for the risk action axis (ADR-0013 decision 1): <c>read</c> when it
    /// declares no writes, <c>write</c> for idempotent writes, otherwise <c>irreversible</c>. Undeclared is worst case.
    /// </summary>
    public string Action => Writes switch
    {
        false => ToolActions.Read,
        true when Idempotent == true => ToolActions.Write,
        _ => ToolActions.Irreversible,
    };

    /// <summary>
    /// The data classes the tool may change: none for a read-only tool, the declared written classes, or every class
    /// when it writes (or may write) without declaring which (worst case).
    /// </summary>
    public IReadOnlyList<string> EffectiveWrittenClasses => Writes switch
    {
        false => [],
        true when DataClassesWritten.Count > 0 => DataClassesWritten,
        _ => DataClasses,
    };

    /// <inheritdoc />
    IReadOnlyList<string> ICatalogCapability.DataClasses => DataClasses;

    /// <summary>
    /// Validates a tool declaration and creates the registered tool.
    /// </summary>
    /// <param name="definition">Declared tool.</param>
    /// <param name="compliance">Active compliance rules (data classes).</param>
    /// <returns>The registered tool.</returns>
    /// <exception cref="DomainRuleException">When the name, schemas or data classes are invalid.</exception>
    public static McpTool From(ToolDefinition definition, ComplianceContext compliance)
    {
        var name = CapabilityRules.Name(CapabilityKind.Tool, definition.Name);
        var dataClasses = CapabilityRules.DataClasses(name, definition.DataClasses, compliance);
        var inputSchema = RequireObjectSchema(definition.InputSchema, name, "inputSchema");
        McpParamHeaderAnnotations.Read(JsonNode.Parse(inputSchema), out var headerErrors);
        if (headerErrors.Count > 0)
        {
            // MCP clients must drop tools with invalid x-mcp-header annotations, so they are refused at registration.
            throw new DomainRuleException("catalog.mcp_header_invalid", $"Tool '{name}' inputSchema: {string.Join("; ", headerErrors)}.");
        }

        var outputSchema = definition.OutputSchema is { Length: > 0 } output ? RequireObjectSchema(output, name, "outputSchema") : null;
        var description = Guard.NotBlank(definition.Description, "description");
        var written = CapabilityRules.DataClasses(name, definition.DataClassesWritten ?? [], compliance);
        var undeclared = written.Except(dataClasses, StringComparer.Ordinal).ToList();
        if (undeclared.Count > 0)
        {
            throw new DomainRuleException("catalog.written_class_undeclared", $"Tool '{name}' writes {string.Join(", ", undeclared)}, which its dataClasses do not list.");
        }

        if (definition.Writes == false && written.Count > 0)
        {
            throw new DomainRuleException("catalog.read_only_writes", $"Tool '{name}' declares writes: false but lists dataClassesWritten.");
        }

        if (definition.DefaultCallsPerMinute is { } rate) Guard.InRange(rate, 1, 100_000, "defaultCallsPerMinute");

        return new McpTool
        {
            Name = name,
            Description = description,
            InputSchema = inputSchema,
            OutputSchema = outputSchema,
            DataClasses = dataClasses,
            RequiredScope = Guard.Optional(definition.RequiredScope),
            InspectionMode = definition.InspectionMode,
            AttestationStatus = definition.AttestationStatus,
            ManifestHash = ComputeManifestHash(name, description, inputSchema, outputSchema),
            DataClassesWritten = written,
            Writes = definition.Writes,
            Idempotent = definition.Writes == true ? definition.Idempotent : null,
            DefaultCallsPerMinute = definition.DefaultCallsPerMinute,
        };
    }

    /// <summary>
    /// Computes the manifest hash of a tool as advertised by a server, for comparison with the pinned value.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="description">Tool description.</param>
    /// <param name="inputSchema">Input schema JSON.</param>
    /// <param name="outputSchema">Output schema JSON, if any.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string ComputeManifestHash(string name, string description, string inputSchema, string? outputSchema) =>
        ToolManifestHash.Compute(name, description, inputSchema, outputSchema);

    /// <inheritdoc />
    bool ICatalogCapability.WithdrawAttestation()
    {
        if (AttestationStatus != ToolAttestationStatus.Attested) return false;
        AttestationStatus = ToolAttestationStatus.Pending;
        return true;
    }

    /// <summary>
    /// Ensures a schema is a JSON object and returns it canonicalized.
    /// </summary>
    private static string RequireObjectSchema(string json, string tool, string field)
    {
        string canonical;
        try
        {
            canonical = CanonicalJson.Canonicalize(Guard.NotBlank(json, field));
        }
        catch (JsonException ex)
        {
            throw new DomainRuleException("validation.json_invalid", $"Invalid JSON: {ex.Message}");
        }

        if (!canonical.StartsWith('{'))
        {
            throw new DomainRuleException("catalog.schema_invalid", $"Tool '{tool}' {field} must be a JSON Schema object.");
        }

        return canonical;
    }
}
