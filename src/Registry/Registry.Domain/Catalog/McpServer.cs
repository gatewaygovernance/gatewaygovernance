using System.Text.RegularExpressions;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Catalog;

/// <summary>
/// An MCP server in the catalog (MG-F01, MG-01): where it lives, who owns it, how credentials are forwarded to it,
/// and the pinned definitions of its tools, prompts and resources.
/// </summary>
public sealed partial class McpServer : AggregateRoot, IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private McpServer()
    {
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Unique catalog key (lower-case slug); also the tool namespace prefix.</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Streamable HTTP endpoint.</summary>
    public string Endpoint { get; private set; } = string.Empty;

    /// <summary>Server version (semver).</summary>
    public string Version { get; private set; } = string.Empty;

    /// <summary>Owning person.</summary>
    public Guid OwnerId { get; private set; }

    /// <summary>Audience the server validates tokens for.</summary>
    public string TokenAudience { get; private set; } = string.Empty;

    /// <summary>Credential forwarding strategy.</summary>
    public CredentialForwarding Forwarding { get; private set; }

    /// <summary>Passthrough exception, if granted.</summary>
    public ForwardingException? ForwardingException { get; private set; }

    /// <summary>Third-party credential the gateway injects (gateway-injected forwarding only, ID-07).</summary>
    public InjectedCredential? InjectedCredential { get; private set; }

    /// <summary>Catalog status.</summary>
    public ServerStatus Status { get; private set; }

    /// <summary>What the server is built on (ADR-0013 decision 2).</summary>
    public ServerStack? Stack { get; private set; }

    /// <summary>Compact JWS over the manifest digest (manifest-signature), as registered.</summary>
    public string? ManifestSignature { get; private set; }

    /// <summary>Trusted key that verified <see cref="ManifestSignature"/> over the current manifest, or <c>null</c> when unsigned or unverified.</summary>
    public string? SignatureKeyId { get; private set; }

    /// <summary>Runbook and on-call (MS-O02).</summary>
    public ServerOperations? Operations { get; private set; }

    /// <summary>Destinations the server may reach (MS-11), sorted.</summary>
    public List<EgressRule> Egress { get; private set; } = [];

    /// <summary>Per-server limits (MS-F09).</summary>
    public ServerBounds? Bounds { get; private set; }

    /// <summary>Registered tools.</summary>
    public List<McpTool> Tools { get; private set; } = [];

    /// <summary>Registered prompts.</summary>
    public List<McpPrompt> Prompts { get; private set; } = [];

    /// <summary>Registered resources and resource templates.</summary>
    public List<McpResource> Resources { get; private set; } = [];

    /// <summary>Every registered capability, tools first.</summary>
    public IEnumerable<ICatalogCapability> Capabilities => Tools.Cast<ICatalogCapability>().Concat(Prompts).Concat(Resources);

    /// <summary>Git commit of the registration.</summary>
    public string? RegistrationCommit { get; private set; }

    /// <summary>Time the registration change merged (onboarding SLA start, MG-O03).</summary>
    public DateTimeOffset? MergedAt { get; private set; }

    /// <summary>Time the server last became Active (onboarding SLA end).</summary>
    public DateTimeOffset? ActivatedAt { get; private set; }

    /// <summary>Registration time.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Last change time.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Registers a new server in Draft.
    /// </summary>
    /// <param name="key">Unique catalog key.</param>
    /// <param name="definition">Server details.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="policy">Catalog rules.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The new server.</returns>
    public static McpServer Register(string key, McpServerDefinition definition, ComplianceContext compliance, CatalogPolicy policy, DateTimeOffset now)
    {
        var normalizedKey = Guard.NotBlank(key, "key");
        if (!KeyPattern().IsMatch(normalizedKey))
        {
            throw new DomainRuleException("catalog.key_invalid", $"Server key '{normalizedKey}' must match {KeyPattern()}.");
        }

        var server = new McpServer { Id = Guid.NewGuid(), Key = normalizedKey, Status = ServerStatus.Draft, CreatedAt = now };
        server.Apply(definition, compliance, policy, now);
        return server;
    }

    /// <summary>
    /// Re-registers the server with new details. An Active server whose endpoint, capability manifests or data classes
    /// change goes back to Draft, so it is not routed until an approver activates it again; otherwise it must still
    /// satisfy the forwarding rules.
    /// </summary>
    /// <param name="definition">New server details.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="policy">Catalog rules.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when anything changed.</returns>
    public bool Update(McpServerDefinition definition, ComplianceContext compliance, CatalogPolicy policy, DateTimeOffset now)
    {
        if (Status == ServerStatus.Retired)
        {
            throw new DomainRuleException("catalog.retired", "A retired server cannot be changed.");
        }

        var reach = Reach();
        var changed = Apply(definition, compliance, policy, now);
        if (changed && Status == ServerStatus.Active && Reach() != reach)
        {
            Status = ServerStatus.Draft;
            Touch(now);
        }
        else if (changed && Status == ServerStatus.Active)
        {
            DomainRuleException.ThrowIfAny(EvaluateForwarding(compliance, now));
        }

        return changed;
    }

    /// <summary>
    /// Grants a time-boxed forwarding exception (ADR-0002) for passthrough or a gateway-injected credential.
    /// </summary>
    /// <param name="approverId">Approver identity.</param>
    /// <param name="reason">Justification.</param>
    /// <param name="expiresAt">Expiry; at most <see cref="CatalogPolicy.MaxForwardingExceptionDays"/> ahead.</param>
    /// <param name="policy">Catalog rules.</param>
    /// <param name="now">Current time.</param>
    public void GrantForwardingException(string approverId, string reason, DateTimeOffset expiresAt, CatalogPolicy policy, DateTimeOffset now)
    {
        if (expiresAt <= now || expiresAt > now.AddDays(policy.MaxForwardingExceptionDays))
        {
            throw new DomainRuleException(
                "catalog.exception_expiry_invalid",
                $"A forwarding exception must expire within {policy.MaxForwardingExceptionDays} days.");
        }

        ForwardingException = new ForwardingException(Guard.NotBlank(approverId, "approverId"), Guard.NotBlank(reason, "reason"), now, expiresAt);
        Touch(now);
    }

    /// <summary>
    /// Makes the server routable after the activation guards pass.
    /// </summary>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Current time.</param>
    public void Activate(ComplianceContext compliance, DateTimeOffset now)
    {
        var violations = new List<GuardViolation>();
        if (Status != ServerStatus.Draft)
        {
            violations.Add(new GuardViolation("lifecycle.invalid_transition", $"Cannot activate a server in {Status}."));
        }

        if (!Capabilities.Any())
        {
            violations.Add(new GuardViolation("catalog.no_tools", "A server must declare at least one tool, prompt or resource."));
        }

        violations.AddRange(EvaluateForwarding(compliance, now));
        DomainRuleException.ThrowIfAny(violations);

        Status = ServerStatus.Active;
        ActivatedAt = now;
        Touch(now);
    }

    /// <summary>
    /// Handles a gateway's report that the server advertises a capability differently from its pinned manifest (rug
    /// pull, C7): its attestation is withdrawn so every gateway stops exposing it, until the server is re-registered and
    /// the capability re-attested. Reports about an older pinned hash (re-registered since) are ignored.
    /// </summary>
    /// <param name="kind">Capability kind.</param>
    /// <param name="name">Capability name.</param>
    /// <param name="pinnedHash">Pinned hash the gateway compared against.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when the capability was withdrawn.</returns>
    public bool FlagManifestMismatch(CapabilityKind kind, string name, string pinnedHash, DateTimeOffset now)
    {
        var capability = Find(kind, name);
        if (capability is null || capability.ManifestHash != pinnedHash || !capability.WithdrawAttestation()) return false;
        Touch(now);
        return true;
    }

    /// <summary>
    /// Records the outcome of verifying the manifest signature against the current manifest.
    /// </summary>
    /// <param name="keyId">Trusted key id that verified it, or <c>null</c>.</param>
    /// <param name="now">Current time.</param>
    public void RecordSignature(string? keyId, DateTimeOffset now)
    {
        if (keyId == SignatureKeyId) return;
        SignatureKeyId = keyId;
        Touch(now);
    }

    /// <summary>
    /// Removes the server from routing permanently.
    /// </summary>
    /// <param name="now">Current time.</param>
    public void Retire(DateTimeOffset now)
    {
        if (Status == ServerStatus.Retired) return;
        Status = ServerStatus.Retired;
        Touch(now);
    }

    /// <summary>
    /// Returns whether any capability touches a regulated category under the active profiles.
    /// </summary>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns><c>true</c> for regulated-data servers.</returns>
    public bool HandlesRegulatedData(ComplianceContext compliance) =>
        Capabilities.SelectMany(c => c.SensitiveCategories(compliance)).Any(compliance.IsRegulated);

    /// <summary>
    /// Checks the ADR-0002 rule: regulated-data servers may use anything but token exchange (passthrough, or a
    /// gateway-injected credential) only under an unexpired exception.
    /// </summary>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>Violations; empty when the configuration is allowed.</returns>
    public IReadOnlyList<GuardViolation> EvaluateForwarding(ComplianceContext compliance, DateTimeOffset now) =>
        Forwarding != CredentialForwarding.TokenExchange
        && HandlesRegulatedData(compliance)
        && (ForwardingException is null || ForwardingException.ExpiresAt <= now)
            ? [Forwarding == CredentialForwarding.PassthroughMtls
                ? new GuardViolation(
                    "catalog.passthrough_requires_exception",
                    "Servers handling regulated data must use token exchange, or hold an unexpired forwarding exception for passthrough.")
                : new GuardViolation(
                    "catalog.injected_requires_exception",
                    "Servers handling regulated data must use token exchange, or hold an unexpired forwarding exception for an injected credential.")]
            : [];

    /// <summary>
    /// Returns a tool by name.
    /// </summary>
    /// <param name="toolName">Tool name.</param>
    /// <returns>The tool, or <c>null</c>.</returns>
    public McpTool? FindTool(string toolName) => Tools.FirstOrDefault(t => t.Name == toolName);

    /// <summary>
    /// Returns a capability by kind and name.
    /// </summary>
    /// <param name="kind">Capability kind.</param>
    /// <param name="name">Capability name.</param>
    /// <returns>The capability, or <c>null</c>.</returns>
    public ICatalogCapability? Find(CapabilityKind kind, string name) =>
        Capabilities.FirstOrDefault(c => c.Kind == kind && c.Name == name);

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id, Key, Name, Endpoint, Version, OwnerId, TokenAudience, Forwarding, ForwardingException, InjectedCredential, Status, Stack, SignatureKeyId, Operations, Egress, Bounds,
        RegistrationCommit, Tools = Tools.Select(t => new { Snapshot = t.ToAuditSnapshot(), t.Writes, t.Idempotent, t.DataClassesWritten, t.DefaultCallsPerMinute }),
        Prompts = Prompts.Select(p => p.ToAuditSnapshot()), Resources = Resources.Select(r => new { Snapshot = r.ToAuditSnapshot(), r.Address }),
    };

    /// <summary>
    /// Validates and assigns the definition; returns whether anything changed.
    /// </summary>
    private bool Apply(McpServerDefinition definition, ComplianceContext compliance, CatalogPolicy policy, DateTimeOffset now)
    {
        var endpoint = ValidateEndpoint(definition.Endpoint, policy);
        var version = Guard.NotBlank(definition.Version, "version");
        if (!SemVerPattern().IsMatch(version))
        {
            throw new DomainRuleException("catalog.version_invalid", $"Version '{version}' is not semantic (MAJOR.MINOR.PATCH).");
        }

        var tools = definition.Tools.Select(t => McpTool.From(t, compliance)).ToList();
        var prompts = (definition.Prompts ?? []).Select(p => McpPrompt.From(p, compliance)).ToList();
        var resources = (definition.Resources ?? []).Select(r => McpResource.From(r, compliance)).ToList();
        RequireUnique(tools.Select(t => t.Name), "tool");
        RequireUnique(prompts.Select(p => p.Name), "prompt");
        RequireUnique(resources.Select(r => r.Name), "resource");
        RequireUnique(resources.Select(r => r.Address), "resource address");

        var name = Guard.NotBlank(definition.Name, "name");
        var audience = Guard.NotBlank(definition.TokenAudience, "tokenAudience");
        var ownerId = Guard.NotEmpty(definition.OwnerId, "ownerId");
        var commit = Guard.Optional(definition.RegistrationCommit);
        var credential = InjectedCredential.Validate(definition.InjectedCredential, definition.Forwarding);
        var stack = NormalizeStack(definition.Stack);
        var signature = Guard.Optional(definition.ManifestSignature);
        var operations = ServerOperations.Normalize(definition.Operations);
        var egress = EgressRule.Normalize(definition.Egress);
        var bounds = ServerBounds.Normalize(definition.Bounds);

        var capabilities = tools.Cast<ICatalogCapability>().Concat(prompts).Concat(resources).ToList();
        var changed = name != Name || endpoint != Endpoint || version != Version || ownerId != OwnerId || audience != TokenAudience
                      || definition.Forwarding != Forwarding || credential != InjectedCredential || commit != RegistrationCommit
                      || stack != Stack || signature != ManifestSignature
                      || operations != Operations || bounds != Bounds || !egress.SequenceEqual(Egress)
                      || !TextSets.SameSequence(capabilities.Select(Fingerprint), Capabilities.Select(Fingerprint));
        if (!changed) return false;

        Name = name;
        Endpoint = endpoint;
        Version = version;
        OwnerId = ownerId;
        TokenAudience = audience;
        Forwarding = definition.Forwarding;
        InjectedCredential = credential;
        Stack = stack;
        ManifestSignature = signature;
        Operations = operations;
        Egress = egress;
        Bounds = bounds;
        SignatureKeyId = null;
        RegistrationCommit = commit;
        MergedAt = definition.MergedAt ?? MergedAt;
        Tools = tools;
        Prompts = prompts;
        Resources = resources;
        Touch(now);
        return true;
    }

    /// <summary>
    /// What an activation approved: the endpoint, and each capability's manifest hash, data classes and writes.
    /// </summary>
    private string Reach() =>
        string.Join('\n', Capabilities
            .Select(c => $"{c.Kind}|{c.ManifestHash}|{string.Join(',', c.DataClasses)}|{(c is McpTool t ? $"{t.Writes}|{string.Join(',', t.DataClassesWritten)}" : string.Empty)}")
            .Order(StringComparer.Ordinal)
            .Prepend(Endpoint));

    /// <summary>
    /// The governance-relevant state of a capability, for change detection.
    /// </summary>
    private static (CapabilityKind, string, ToolAttestationStatus, string?, InspectionMode?, string, string) Fingerprint(ICatalogCapability c) =>
        (c.Kind, c.ManifestHash, c.AttestationStatus, c.RequiredScope, c.InspectionMode, string.Join(',', c.DataClasses),
         c is McpTool t ? $"{t.Writes}|{t.Idempotent}|{string.Join(',', t.DataClassesWritten)}|{t.DefaultCallsPerMinute}" : string.Empty);

    /// <summary>
    /// Trims the declared stack; an empty declaration is none.
    /// </summary>
    private static ServerStack? NormalizeStack(ServerStack? stack)
    {
        if (stack is null) return null;
        var normalized = new ServerStack(Guard.Optional(stack.SdkName), Guard.Optional(stack.SdkVersion), Guard.Optional(stack.ScaffoldVersion), Guard.Optional(stack.ProtocolVersion));
        return normalized == new ServerStack(null, null, null, null) ? null : normalized;
    }

    /// <summary>
    /// Refuses a registration that declares the same name or address twice.
    /// </summary>
    private static void RequireUnique(IEnumerable<string> values, string what)
    {
        var duplicate = values.GroupBy(v => v, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new DomainRuleException($"catalog.{what.Replace(' ', '_')}_duplicate", $"The {what} '{duplicate.Key}' is declared more than once.");
        }
    }

    /// <summary>
    /// Requires an absolute HTTPS URL without credentials (HTTP only when explicitly allowed for local development).
    /// </summary>
    private static string ValidateEndpoint(string endpoint, CatalogPolicy policy)
    {
        var text = Guard.NotBlank(endpoint, "endpoint");
        var valid = Uri.TryCreate(text, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || (policy.AllowInsecureEndpoints && uri.Scheme == Uri.UriSchemeHttp))
                    && string.IsNullOrEmpty(uri.UserInfo);
        return valid
            ? uri!.ToString()
            : throw new DomainRuleException("catalog.endpoint_invalid", "The endpoint must be an absolute https:// URL without embedded credentials.");
    }

    /// <summary>
    /// Updates the change time and raises <see cref="CatalogChanged"/>.
    /// </summary>
    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Raise(new CatalogChanged(Id, Key, Version, Status, now));
    }

    /// <summary>Catalog keys: lower-case slug, 2-63 characters.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,62}$")]
    private static partial Regex KeyPattern();

    /// <summary>Semantic version MAJOR.MINOR.PATCH with optional pre-release/build suffix.</summary>
    [GeneratedRegex(@"^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVerPattern();
}
