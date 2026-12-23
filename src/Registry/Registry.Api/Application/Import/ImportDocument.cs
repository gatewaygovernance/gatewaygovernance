namespace Registry.Api.Application.Import;

/// <summary>
/// YAML/JSON shape of a bulk-import document (registration campaign, RG-A01). Entities are matched by natural key:
/// people by email, themes and vendors by name, agents by external key. Cross-references use those keys too.
/// </summary>
internal sealed class ImportDocument
{
    /// <summary>People to upsert.</summary>
    public List<PersonImport> Persons { get; set; } = [];

    /// <summary>Business themes to upsert; a parent must appear earlier in the list or already exist.</summary>
    public List<ThemeImport> Themes { get; set; } = [];

    /// <summary>Vendors and agreements to upsert.</summary>
    public List<VendorImport> Vendors { get; set; } = [];

    /// <summary>Agents to upsert.</summary>
    public List<AgentImport> Agents { get; set; } = [];
}

/// <summary>Import shape of a person.</summary>
internal sealed class PersonImport
{
    /// <summary>Display name.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Email (natural key).</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Identity provider id.</summary>
    public string? IdentityProviderId { get; set; }

    /// <summary>Subject at the identity provider.</summary>
    public string? IdentityProviderSubject { get; set; }

    /// <summary>Whether the person is active.</summary>
    public bool Active { get; set; } = true;
}

/// <summary>Import shape of a business theme.</summary>
internal sealed class ThemeImport
{
    /// <summary>Theme name (natural key).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Parent theme name.</summary>
    public string? Parent { get; set; }

    /// <summary>Description.</summary>
    public string? Description { get; set; }
}

/// <summary>Import shape of a vendor.</summary>
internal sealed class VendorImport
{
    /// <summary>Vendor name (natural key).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Agreements held.</summary>
    public List<AgreementImport> Agreements { get; set; } = [];
}

/// <summary>Import shape of a vendor agreement.</summary>
internal sealed class AgreementImport
{
    /// <summary>Agreement type id from the active profiles.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Status: draft, active or terminated.</summary>
    public string Status { get; set; } = "active";

    /// <summary>Effective date (yyyy-MM-dd).</summary>
    public string EffectiveDate { get; set; } = string.Empty;

    /// <summary>Expiry date (yyyy-MM-dd), if any.</summary>
    public string? ExpiryDate { get; set; }

    /// <summary>Document reference.</summary>
    public string? DocumentReference { get; set; }
}

/// <summary>Import shape of an agent.</summary>
internal sealed class AgentImport
{
    /// <summary>External key (natural key).</summary>
    public string ExternalKey { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Sponsor email.</summary>
    public string SponsorEmail { get; set; } = string.Empty;

    /// <summary>Operator email.</summary>
    public string? OperatorEmail { get; set; }

    /// <summary>Reviewer email.</summary>
    public string? ReviewerEmail { get; set; }

    /// <summary>Agent class (application or enterprise); optional, assigned by <see cref="CreatedVia"/> (agent-class).</summary>
    public string? Class { get; set; }

    /// <summary>Risk tier 1-4.</summary>
    public int RiskTier { get; set; }

    /// <summary>Sensitive data category ids.</summary>
    public List<string> SensitiveDataCategories { get; set; } = [];

    /// <summary>Business theme name.</summary>
    public string Theme { get; set; } = string.Empty;

    /// <summary>Creation path: engineering-pipeline or low-code.</summary>
    public string CreatedVia { get; set; } = "engineering-pipeline";

    /// <summary>Registering git commit.</summary>
    public string? RegistrationCommit { get; set; }

    /// <summary>Environments.</summary>
    public List<EnvironmentImport> Environments { get; set; } = [];

    /// <summary>Models used.</summary>
    public List<ModelImport> ModelsUsed { get; set; } = [];

    /// <summary>Connectors used.</summary>
    public List<ConnectorImport> Connectors { get; set; } = [];
}

/// <summary>Import shape of an agent environment.</summary>
internal sealed class EnvironmentImport
{
    /// <summary>Environment type: dev, staging or prod.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Identity principal id.</summary>
    public string IdentityPrincipalId { get; set; } = string.Empty;
}

/// <summary>Import shape of a model reference.</summary>
internal sealed class ModelImport
{
    /// <summary>Vendor name.</summary>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Model id.</summary>
    public string ModelId { get; set; } = string.Empty;
}

/// <summary>Import shape of a connector reference.</summary>
internal sealed class ConnectorImport
{
    /// <summary>MCP server catalog key.</summary>
    public string McpServerKey { get; set; } = string.Empty;

    /// <summary>Vendor name, or null for first-party connectors.</summary>
    public string? Vendor { get; set; }

    /// <summary>SDK version.</summary>
    public string? SdkVersion { get; set; }

    /// <summary>Scaffold version.</summary>
    public string? ScaffoldVersion { get; set; }
}
