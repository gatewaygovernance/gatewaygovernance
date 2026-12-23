using Registry.Contracts.Catalog;
using Registry.Contracts.People;

namespace Registry.ConfigApplier;

/// <summary>
/// Applies <c>config/servers</c> to the catalog. Registration is idempotent; activation is deliberately left to an
/// approver (separation between the pipeline and approval).
/// </summary>
/// <param name="client">Registry client.</param>
/// <param name="options">Applier options.</param>
internal sealed class ServerConfigApplier(RegistryClient client, ApplierOptions options)
{
    /// <summary>
    /// Registers or re-registers every server file.
    /// </summary>
    /// <param name="servers">Parsed server files.</param>
    /// <param name="log">Plan / result output.</param>
    /// <returns>A task completing when all servers are applied.</returns>
    public async Task ApplyAsync(IReadOnlyList<(string Name, ServerDocument Document)> servers, TextWriter log)
    {
        List<PersonResponse> people = options.DryRun ? [] : await client.SendAsync<List<PersonResponse>>(HttpMethod.Get, "/v1/persons");
        foreach (var (name, document) in servers)
        {
            if (document.Key != name)
            {
                throw new InvalidOperationException($"servers/{name}.yaml declares key '{document.Key}'; file name and key must match.");
            }

            if (options.DryRun)
            {
                log.WriteLine($"[plan] register server '{document.Key}' ({document.Tools.Count} tools, {document.Prompts.Count} prompts, {document.Resources.Count} resources, {document.Forwarding})");
                continue;
            }

            var owner = Person(people, document.OwnerEmail, $"Owner of server '{document.Key}'");
            var credential = document.InjectedCredential is { } c
                ? new InjectedCredentialDto(c.SecretRef, c.HeaderName, c.Scheme, Person(people, c.OwnerEmail, $"Credential owner of server '{document.Key}'").Id, c.RotationDays, c.DeviationReference)
                : null;
            var result = await client.SendAsync<McpServerResponse>(HttpMethod.Put, $"/v1/catalog/servers/{document.Key}", ToRequest(document, owner.Id, credential));
            log.WriteLine($"[applied] server '{result.Key}' v{result.Version} status={result.Status}");
        }
    }

    /// <summary>
    /// Converts a server document into a registration request.
    /// </summary>
    private McpServerRequest ToRequest(ServerDocument document, Guid ownerId, InjectedCredentialDto? credential) => new(
        document.Name,
        document.Endpoint,
        document.Version,
        ownerId,
        document.TokenAudience,
        Parse<CredentialForwarding>(document.Forwarding),
        document.Tools.Select(t => new ToolDto(
            t.Name, t.Description, t.InputSchema, t.OutputSchema, t.DataClasses!, t.RequiredScope, Parse<ToolAttestationStatus>(t.AttestationStatus),
            DataClassesWritten: t.DataClassesWritten, Writes: t.Writes, Idempotent: t.Idempotent, DefaultCallsPerMinute: t.DefaultCallsPerMinute)).ToList(),
        options.Commit,
        options.MergedAt,
        document.Prompts.Select(p => new PromptDto(
            p.Name, p.Description, p.Arguments.Select(a => new PromptArgumentSpec(a.Name, a.Description, a.Required)).ToList(),
            p.DataClasses, p.RequiredScope, Parse<ToolAttestationStatus>(p.AttestationStatus))).ToList(),
        document.Resources.Select(r => new ResourceDto(
            r.Name, r.Uri, r.UriTemplate, r.Description, r.MimeType, r.DataClasses, r.RequiredScope, Parse<ToolAttestationStatus>(r.AttestationStatus))).ToList(),
        credential,
        document.Stack is { } stack ? new ServerStackDto(stack.Sdk?.Name, stack.Sdk?.Version, stack.Scaffold, stack.ProtocolVersion) : null,
        document.ManifestSignature,
        document.RunbookUrl,
        document.OnCall,
        document.Egress.Select(e => new EgressRuleDto(e.Host, e.Port, e.Cidr)).ToList(),
        document.Bounds is { } bounds ? new ServerBoundsSpec(bounds.TimeoutSeconds, bounds.MaxResponseBytes, bounds.MaxItems) : null);

    /// <summary>
    /// Resolves a registered person by email.
    /// </summary>
    private static PersonResponse Person(IEnumerable<PersonResponse> people, string email, string role) =>
        people.FirstOrDefault(p => string.Equals(p.Email, email, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"{role} '{email}' is not registered.");

    /// <summary>
    /// Parses kebab-case enum text.
    /// </summary>
    private static TEnum Parse<TEnum>(string text)
        where TEnum : struct, Enum =>
        Enum.Parse<TEnum>(text.Replace("-", string.Empty), ignoreCase: true);
}
