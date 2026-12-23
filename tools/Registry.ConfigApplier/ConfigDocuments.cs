namespace Registry.ConfigApplier;

/// <summary>YAML shape of <c>config/servers/{key}.yaml</c>.</summary>
internal sealed class ServerDocument
{
    /// <summary>Catalog key (must match the file name).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Endpoint URL.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>Semantic version.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Owner email (resolved to a person id).</summary>
    public string OwnerEmail { get; set; } = string.Empty;

    /// <summary>Token audience.</summary>
    public string TokenAudience { get; set; } = string.Empty;

    /// <summary>Forwarding strategy: token-exchange (default), passthrough-mtls or gateway-injected.</summary>
    public string Forwarding { get; set; } = "token-exchange";

    /// <summary>Third-party credential the gateway injects (gateway-injected forwarding only, ID-07).</summary>
    public InjectedCredentialDocument? InjectedCredential { get; set; }

    /// <summary>SDK, scaffold and protocol (ADR-0013).</summary>
    public StackDocument? Stack { get; set; }

    /// <summary>Compact JWS over the manifest digest (manifest-signature), from the build pipeline.</summary>
    public string? ManifestSignature { get; set; }

    /// <summary>Runbook link (MS-O02).</summary>
    public string? RunbookUrl { get; set; }

    /// <summary>On-call rota or contact (MS-O02).</summary>
    public string? OnCall { get; set; }

    /// <summary>Destinations the server may reach (MS-11); also rendered into the isolation chart's egress values.</summary>
    public List<EgressDocument> Egress { get; set; } = [];

    /// <summary>Per-server limits (MS-F09).</summary>
    public BoundsDocument? Bounds { get; set; }

    /// <summary>Tools.</summary>
    public List<ToolDocument> Tools { get; set; } = [];

    /// <summary>Prompts.</summary>
    public List<PromptDocument> Prompts { get; set; } = [];

    /// <summary>Resources and resource templates.</summary>
    public List<ResourceDocument> Resources { get; set; } = [];
}

/// <summary>YAML shape of an injected-credential reference (the value lives in the secret store, never here).</summary>
internal sealed class InjectedCredentialDocument
{
    /// <summary>Secret reference in the gateway's mounted secret store.</summary>
    public string SecretRef { get; set; } = string.Empty;

    /// <summary>Header the credential is sent in.</summary>
    public string HeaderName { get; set; } = "Authorization";

    /// <summary>Optional scheme prefix (e.g. Bearer).</summary>
    public string? Scheme { get; set; }

    /// <summary>Credential owner email (resolved to a person id).</summary>
    public string OwnerEmail { get; set; } = string.Empty;

    /// <summary>Rotation schedule in days.</summary>
    public int RotationDays { get; set; } = 90;

    /// <summary>Reference to the approved ID-02 deviation.</summary>
    public string DeviationReference { get; set; } = string.Empty;
}

/// <summary>YAML shape of a prompt.</summary>
internal sealed class PromptDocument
{
    /// <summary>Prompt name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Description.</summary>
    public string? Description { get; set; }

    /// <summary>Arguments.</summary>
    public List<PromptArgumentDocument> Arguments { get; set; } = [];

    /// <summary>Data classes the rendered prompt can contain.</summary>
    public List<string> DataClasses { get; set; } = [];

    /// <summary>Minimum exchange scope.</summary>
    public string? RequiredScope { get; set; }

    /// <summary>Attestation status: pending, attested or expired.</summary>
    public string AttestationStatus { get; set; } = "pending";
}

/// <summary>YAML shape of a prompt argument.</summary>
internal sealed class PromptArgumentDocument
{
    /// <summary>Argument name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Description.</summary>
    public string? Description { get; set; }

    /// <summary>Whether the argument is required.</summary>
    public bool Required { get; set; }
}

/// <summary>YAML shape of a resource or resource template.</summary>
internal sealed class ResourceDocument
{
    /// <summary>Resource name (what contracts grant).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Static URI (exactly one of uri and uriTemplate).</summary>
    public string? Uri { get; set; }

    /// <summary>URI template with simple {name} variables.</summary>
    public string? UriTemplate { get; set; }

    /// <summary>Description.</summary>
    public string? Description { get; set; }

    /// <summary>MIME type.</summary>
    public string? MimeType { get; set; }

    /// <summary>Data classes the contents can contain.</summary>
    public List<string> DataClasses { get; set; } = [];

    /// <summary>Minimum exchange scope.</summary>
    public string? RequiredScope { get; set; }

    /// <summary>Attestation status: pending, attested or expired.</summary>
    public string AttestationStatus { get; set; } = "pending";
}

/// <summary>YAML shape of a tool.</summary>
internal sealed class ToolDocument
{
    /// <summary>Tool name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Description.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Input schema as JSON text.</summary>
    public string InputSchema { get; set; } = string.Empty;

    /// <summary>Output schema as JSON text.</summary>
    public string? OutputSchema { get; set; }

    /// <summary>Data classes; <c>null</c> when the file omits them, which tool-metadata refuses.</summary>
    public List<string>? DataClasses { get; set; }

    /// <summary>Minimum exchange scope.</summary>
    public string? RequiredScope { get; set; }

    /// <summary>Attestation status: pending, attested or expired.</summary>
    public string AttestationStatus { get; set; } = "pending";

    /// <summary>Data classes the tool creates or changes.</summary>
    public List<string>? DataClassesWritten { get; set; }

    /// <summary>Whether the tool changes state.</summary>
    public bool? Writes { get; set; }

    /// <summary>Whether repeating a call has no further effect.</summary>
    public bool? Idempotent { get; set; }

    /// <summary>Rate ceiling when a grant sets none.</summary>
    public int? DefaultCallsPerMinute { get; set; }
}

/// <summary>YAML shape of <c>config/contracts/{agent}.yaml</c>.</summary>
internal sealed class ContractDocument
{
    /// <summary>Agent external key.</summary>
    public string Agent { get; set; } = string.Empty;

    /// <summary>Start of the enforceable window (ISO 8601).</summary>
    public string EffectiveFrom { get; set; } = string.Empty;

    /// <summary>End of the window (ISO 8601), if any.</summary>
    public string? ExpiresAt { get; set; }

    /// <summary>Agent-wide ceiling.</summary>
    public int? AgentCallsPerMinute { get; set; }

    /// <summary>End of a migration shadow period (ISO 8601, at most 14 days after the start), if any.</summary>
    public string? ShadowUntil { get; set; }

    /// <summary>Grants.</summary>
    public List<GrantDocument> Grants { get; set; } = [];

    /// <summary>Spend and usage ceilings (ADR-0016).</summary>
    public List<BudgetDocument> Budgets { get; set; } = [];

    /// <summary>Handoff routes per persona (ADR-0021).</summary>
    public List<HandoffDocument> Handoff { get; set; } = [];
}

/// <summary>YAML shape of a handoff route.</summary>
internal sealed class HandoffDocument
{
    /// <summary>Persona.</summary>
    public string Persona { get; set; } = string.Empty;

    /// <summary>Receiving role.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Channel name.</summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>Acknowledgement SLA in minutes.</summary>
    public int AckMinutes { get; set; } = 15;

    /// <summary><c>hold</c> or <c>close</c>.</summary>
    public string Fallback { get; set; } = "hold";

    /// <summary>Whether the raw transcript may be sent.</summary>
    public bool TranscriptAllowed { get; set; }

    /// <summary>Whether the role is a person reachable in real time.</summary>
    public bool RealTime { get; set; }
}

/// <summary>YAML shape of a contract budget.</summary>
internal sealed class BudgetDocument
{
    /// <summary>Persona, or empty for the whole agent.</summary>
    public string? Persona { get; set; }

    /// <summary>Model tokens per UTC day.</summary>
    public long? TokensPerDay { get; set; }

    /// <summary>Spend per calendar month.</summary>
    public decimal? SpendPerMonth { get; set; }

    /// <summary>ISO 4217 currency.</summary>
    public string? Currency { get; set; }
}

/// <summary>YAML shape of a grant.</summary>
internal sealed class GrantDocument
{
    /// <summary>Persona.</summary>
    public string Persona { get; set; } = string.Empty;

    /// <summary>Server key.</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>Tool name (exactly one of tool, prompt and resource).</summary>
    public string? Tool { get; set; }

    /// <summary>Prompt name.</summary>
    public string? Prompt { get; set; }

    /// <summary>Resource name.</summary>
    public string? Resource { get; set; }

    /// <summary>Acknowledged data classes.</summary>
    public List<string> DataClasses { get; set; } = [];

    /// <summary>Per-capability ceiling.</summary>
    public int? CallsPerMinute { get; set; }

    /// <summary>Whether telemetry may record content for this grant (OB-S01).</summary>
    public bool CaptureContent { get; set; }

    /// <summary>
    /// The granted capability's kind and name.
    /// </summary>
    /// <returns>Kind (<c>tool</c>, <c>prompt</c>, <c>resource</c>) and name.</returns>
    /// <exception cref="InvalidOperationException">When not exactly one capability is named.</exception>
    public (string Kind, string Name) Capability()
    {
        (string Kind, string? Name)[] named = [("tool", Tool), ("prompt", Prompt), ("resource", Resource)];
        var set = named.Where(n => !string.IsNullOrWhiteSpace(n.Name)).ToList();
        return set.Count == 1
            ? (set[0].Kind, set[0].Name!)
            : throw new InvalidOperationException($"Grant for persona '{Persona}' on '{Server}' must name exactly one of tool, prompt and resource.");
    }
}

/// <summary>YAML shape of <c>config/personas/{name}.yaml</c>: one or more personas (ADR-0012).</summary>
internal sealed class PersonaFileDocument
{
    /// <summary>Personas in the file.</summary>
    public List<PersonaDocument> Personas { get; set; } = [];
}

/// <summary>YAML shape of one persona.</summary>
internal sealed class PersonaDocument
{
    /// <summary>Persona id carried in subject tokens.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary><c>internal</c> or <c>external</c>.</summary>
    public string Audience { get; set; } = "internal";

    /// <summary>Gateway identity provider whose tokens carry the persona.</summary>
    public string? IdentityProvider { get; set; }

    /// <summary>NIST SP 800-63 levels.</summary>
    public AssuranceDocument? Assurance { get; set; }

    /// <summary>Regulated categories the persona may be granted.</summary>
    public List<string> RegulatedCategories { get; set; } = [];

    /// <summary>Owner's e-mail (a registered person).</summary>
    public string? OwnerEmail { get; set; }

    /// <summary>Review date (<c>yyyy-MM-dd</c>).</summary>
    public string? ReviewBy { get; set; }

    /// <summary><c>live</c> or <c>reserved</c>.</summary>
    public string Status { get; set; } = "live";
}

/// <summary>YAML shape of assurance levels.</summary>
internal sealed class AssuranceDocument
{
    /// <summary>Identity assurance level.</summary>
    public int Ial { get; set; } = 1;

    /// <summary>Authenticator assurance level.</summary>
    public int Aal { get; set; } = 1;

    /// <summary>Federation assurance level.</summary>
    public int Fal { get; set; } = 1;
}

/// <summary>YAML shape of a server's stack.</summary>
internal sealed class StackDocument
{
    /// <summary>MCP SDK name and version.</summary>
    public SdkDocument? Sdk { get; set; }

    /// <summary>Scaffold version.</summary>
    public string? Scaffold { get; set; }

    /// <summary>MCP protocol revision.</summary>
    public string? ProtocolVersion { get; set; }
}

/// <summary>YAML shape of an SDK reference.</summary>
internal sealed class SdkDocument
{
    /// <summary>SDK name.</summary>
    public string? Name { get; set; }

    /// <summary>SDK version.</summary>
    public string? Version { get; set; }
}

/// <summary>YAML shape of an egress rule.</summary>
internal sealed class EgressDocument
{
    /// <summary>Host name.</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>TCP port.</summary>
    public int Port { get; set; } = 443;

    /// <summary>Address range, when known.</summary>
    public string? Cidr { get; set; }
}

/// <summary>YAML shape of per-server bounds.</summary>
internal sealed class BoundsDocument
{
    /// <summary>Longest call in seconds.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Largest reply in bytes.</summary>
    public int? MaxResponseBytes { get; set; }

    /// <summary>Most entries in a result list.</summary>
    public int? MaxItems { get; set; }
}
