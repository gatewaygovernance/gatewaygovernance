using Platform.Security.Manifests;
using Platform.Security.Mcp;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Catalog;

/// <summary>
/// A registered resource: one static URI, or a URI template whose <c>{name}</c> variables each match a single path
/// segment (<see cref="UriTemplates"/>). The resource name is what contracts grant and audit records name; URIs, which
/// can carry identifiers, are never audited.
/// </summary>
public sealed class McpResource : ICatalogCapability
{
    /// <summary>Required by EF Core for materialization.</summary>
    private McpResource()
    {
    }

    /// <inheritdoc />
    public CapabilityKind Kind => CapabilityKind.Resource;

    /// <summary>Resource name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Static URI, or <c>null</c> for a template.</summary>
    public string? Uri { get; private set; }

    /// <summary>URI template, or <c>null</c> for a static resource.</summary>
    public string? UriTemplate { get; private set; }

    /// <summary>Description.</summary>
    public string? Description { get; private set; }

    /// <summary>MIME type.</summary>
    public string? MimeType { get; private set; }

    /// <summary>Data classes, sorted.</summary>
    public List<string> DataClasses { get; private set; } = [];

    /// <summary>Minimum scope for token exchange.</summary>
    public string? RequiredScope { get; private set; }

    /// <summary>Inspection mode override.</summary>
    public InspectionMode? InspectionMode { get; private set; }

    /// <summary>Attestation state.</summary>
    public ToolAttestationStatus AttestationStatus { get; private set; }

    /// <summary>SHA-256 of the canonical (name, URI or template, description, MIME type).</summary>
    public string ManifestHash { get; private set; } = string.Empty;

    /// <inheritdoc />
    IReadOnlyList<string> ICatalogCapability.DataClasses => DataClasses;

    /// <summary>The URI or template, whichever is set.</summary>
    public string Address => Uri ?? UriTemplate ?? string.Empty;

    /// <summary>
    /// Validates a resource declaration and creates the registered resource.
    /// </summary>
    /// <param name="definition">Declared resource.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>The registered resource.</returns>
    /// <exception cref="DomainRuleException">When the name, address or data classes are invalid.</exception>
    public static McpResource From(ResourceDefinition definition, ComplianceContext compliance)
    {
        var name = CapabilityRules.Name(CapabilityKind.Resource, definition.Name);
        var uri = Guard.Optional(definition.Uri);
        var template = Guard.Optional(definition.UriTemplate);
        if ((uri is null) == (template is null))
        {
            throw new DomainRuleException("catalog.resource_address_invalid", $"Resource '{name}' must declare exactly one of uri and uriTemplate.");
        }

        if (uri is not null && (!AbsoluteUris.IsAbsolute(uri) || uri.Contains('{') || uri.Contains('}')))
        {
            throw new DomainRuleException("catalog.resource_address_invalid", $"Resource '{name}' uri must be an absolute URI without template expressions.");
        }

        if (template is not null && !UriTemplates.IsSupported(template, out var error))
        {
            throw new DomainRuleException("catalog.resource_address_invalid", $"Resource '{name}' uriTemplate is not supported: {error}.");
        }

        var description = Guard.Optional(definition.Description);
        var mimeType = Guard.Optional(definition.MimeType);
        return new McpResource
        {
            Name = name,
            Uri = uri,
            UriTemplate = template,
            Description = description,
            MimeType = mimeType,
            DataClasses = CapabilityRules.DataClasses(name, definition.DataClasses, compliance),
            RequiredScope = Guard.Optional(definition.RequiredScope),
            InspectionMode = definition.InspectionMode,
            AttestationStatus = definition.AttestationStatus,
            ManifestHash = ResourceManifestHash.Compute(name, uri, template, description, mimeType),
        };
    }

    /// <inheritdoc />
    bool ICatalogCapability.WithdrawAttestation()
    {
        if (AttestationStatus != ToolAttestationStatus.Attested) return false;
        AttestationStatus = ToolAttestationStatus.Pending;
        return true;
    }
}
