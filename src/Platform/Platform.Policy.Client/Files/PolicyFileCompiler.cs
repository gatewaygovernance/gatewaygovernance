using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Configuration;
using Platform.Policy;
using Platform.Security.Manifests;

namespace Platform.Policy.Client.Files;

/// <summary>
/// Turns a policy file into effective policies by principal, with the checks the registry would otherwise make:
/// every grant names a server and capability in the file's catalog, principals are unique, and required fields are
/// present. A capability without a <c>manifestHash</c> is pinned to its definition in the file, which is reviewed in
/// git like any pin.
/// </summary>
public static class PolicyFileCompiler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    /// <summary>
    /// Compiles a policy file.
    /// </summary>
    /// <param name="text">YAML or JSON text.</param>
    /// <param name="source">File name for messages.</param>
    /// <returns>Policies by principal id.</returns>
    /// <exception cref="InvalidOperationException">Listing every problem found.</exception>
    public static IReadOnlyDictionary<string, EffectivePolicyDto> Compile(string text, string source) => Read(text, source).Policies;

    /// <summary>
    /// Compiles a policy file into policies and model allowlists.
    /// </summary>
    /// <param name="text">YAML or JSON text.</param>
    /// <param name="source">File name for messages.</param>
    /// <returns>The compiled file.</returns>
    /// <exception cref="InvalidOperationException">Listing every problem found.</exception>
    public static CompiledPolicyFile Read(string text, string source)
    {
        PolicyFileDocument document;
        try
        {
            var node = YamlJson.Parse(text, source) ?? throw new InvalidOperationException($"{source}: the policy file is empty.");
            InlineSchemas(node);
            document = node.Deserialize<PolicyFileDocument>(Json) ?? throw new InvalidOperationException($"{source}: the policy file is empty.");
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new InvalidOperationException($"{source}: {ex.Message}", ex);
        }

        var errors = new List<string>();
        var servers = Servers(document, errors);
        var policies = new Dictionary<string, EffectivePolicyDto>(StringComparer.Ordinal);
        var models = new Dictionary<string, ModelAllowlist>(StringComparer.Ordinal);
        foreach (var (agent, index) in (document.Agents ?? []).Select((a, i) => (a, i)))
        {
            if (Policy(agent, $"agents[{index}]", servers, document.Compliance, errors) is not { } policy) continue;
            if (!policies.TryAdd(policy.PrincipalId, policy)) errors.Add($"agents[{index}]: principal '{policy.PrincipalId}' is listed more than once.");
            models[policy.PrincipalId] = Allowlist(policy.PrincipalId, agent.Models ?? [], $"agents[{index}]", errors);
        }

        if (policies.Count == 0 && errors.Count == 0) errors.Add("The policy file lists no agents.");
        if (errors.Count > 0) throw new InvalidOperationException($"Policy file '{source}' is invalid:{Environment.NewLine}  - {string.Join($"{Environment.NewLine}  - ", errors)}");
        return new CompiledPolicyFile(policies, models);
    }

    /// <summary>
    /// Builds an agent's model allowlist; every model needs a key and at least one version.
    /// </summary>
    private static ModelAllowlist Allowlist(string principal, IReadOnlyList<PolicyFileModel> models, string where, List<string> errors)
    {
        foreach (var model in models.Where(m => string.IsNullOrWhiteSpace(m.Key) || string.IsNullOrWhiteSpace(m.ModelId) || m.Versions is not { Count: > 0 }))
        {
            errors.Add($"{where}: model '{model.Key}' needs a key, the approved provider modelId and at least one version.");
        }

        return new ModelAllowlist(principal, [.. models
            .Where(m => !string.IsNullOrWhiteSpace(m.Key) && !string.IsNullOrWhiteSpace(m.ModelId) && m.Versions is { Count: > 0 })
            .Select(m => new AllowedModel(m.Key!, m.ModelId!, m.Versions!, null, m.DataClasses ?? []))]);
    }

    /// <summary>
    /// Validates the catalog and pins capabilities that carry no manifest hash.
    /// </summary>
    private static Dictionary<string, CatalogServerDto> Servers(PolicyFileDocument document, List<string> errors)
    {
        var servers = new Dictionary<string, CatalogServerDto>(StringComparer.Ordinal);
        foreach (var (server, index) in (document.Servers ?? []).Select((s, i) => (s, i)))
        {
            var where = $"servers[{index}]";
            if (string.IsNullOrWhiteSpace(server.Key) || string.IsNullOrWhiteSpace(server.Endpoint) || string.IsNullOrWhiteSpace(server.CredentialForwarding))
            {
                errors.Add($"{where}: key, endpoint and credentialForwarding are required.");
                continue;
            }

            var pinned = server with
            {
                Name = string.IsNullOrWhiteSpace(server.Name) ? server.Key : server.Name,
                Tools = [.. (server.Tools ?? []).Select(t => string.IsNullOrEmpty(t.ManifestHash) ? t with { ManifestHash = ToolManifestHash.Compute(t.Name, t.Description, t.InputSchema, t.OutputSchema) } : t)],
                Prompts = server.Prompts?.Select(p => string.IsNullOrEmpty(p.ManifestHash)
                    ? p with { ManifestHash = PromptManifestHash.Compute(p.Name, p.Description, p.Arguments.Select(a => new PromptArgumentManifest(a.Name, a.Description, a.Required))) }
                    : p).ToList(),
                Resources = server.Resources?.Select(r => string.IsNullOrEmpty(r.ManifestHash)
                    ? r with { ManifestHash = ResourceManifestHash.Compute(r.Name, r.Uri, r.UriTemplate, r.Description, r.MimeType) }
                    : r).ToList(),
            };
            if (!servers.TryAdd(pinned.Key, pinned)) errors.Add($"{where}: server '{pinned.Key}' is listed more than once.");
        }

        return servers;
    }

    /// <summary>
    /// Builds one agent's policy, checking its grants against the catalog.
    /// </summary>
    private static EffectivePolicyDto? Policy(
        PolicyFileAgent agent, string where, Dictionary<string, CatalogServerDto> servers, ComplianceSettingsDto? compliance, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(agent.ExternalKey) || string.IsNullOrWhiteSpace(agent.PrincipalId) || string.IsNullOrWhiteSpace(agent.Environment))
        {
            errors.Add($"{where}: externalKey, principalId and environment are required.");
            return null;
        }

        var grants = agent.Grants ?? [];
        foreach (var grant in grants)
        {
            if (!servers.TryGetValue(grant.ServerKey, out var server))
            {
                errors.Add($"{where}: grant for '{grant.ToolName}' names unknown server '{grant.ServerKey}'.");
            }
            else if (server.Find(grant.Kind, grant.ToolName) is null)
            {
                errors.Add($"{where}: server '{grant.ServerKey}' has no {grant.Kind} '{grant.ToolName}'.");
            }
        }

        var referenced = grants.Select(g => g.ServerKey).Distinct(StringComparer.Ordinal).Where(servers.ContainsKey).Select(k => servers[k]).ToList();
        return new EffectivePolicyDto(
            agent.AgentId ?? DerivedId(agent.ExternalKey),
            agent.ExternalKey,
            agent.Name ?? agent.ExternalKey,
            agent.LifecycleState ?? "active",
            agent.Environment,
            agent.PrincipalId,
            agent.SponsorId ?? Guid.Empty,
            ContractId: null,
            ContractVersion: null,
            agent.AgentCallsPerMinute,
            grants,
            referenced,
            compliance,
            agent.ShadowUntil,
            RiskTier: agent.RiskTier,
            Budgets: agent.Budgets,
            Escalation: agent.Escalation);
    }

    /// <summary>
    /// Lets authors write schemas as YAML: an object-valued <c>inputSchema</c> or <c>outputSchema</c> becomes the JSON
    /// text the catalog record carries.
    /// </summary>
    private static void InlineSchemas(JsonNode root)
    {
        foreach (var tool in (root["servers"] as JsonArray ?? []).SelectMany(s => s?["tools"] as JsonArray ?? []).OfType<JsonObject>())
        {
            foreach (var key in new[] { "inputSchema", "outputSchema" })
            {
                if (tool[key] is JsonObject schema) tool[key] = schema.ToJsonString();
            }
        }
    }

    /// <summary>
    /// A stable agent id from the external key, so audit events correlate across restarts.
    /// </summary>
    private static Guid DerivedId(string externalKey) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("policy-file-agent:" + externalKey)).AsSpan(0, 16));
}
