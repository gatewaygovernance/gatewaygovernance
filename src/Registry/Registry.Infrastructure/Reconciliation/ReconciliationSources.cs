using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Graph.Models;

namespace Registry.Infrastructure.Reconciliation;

/// <summary>
/// Reconciliation settings, bound from <c>Reconciliation</c>.
/// </summary>
public sealed class ReconciliationOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Reconciliation";

    /// <summary>Whether the scheduled job runs.</summary>
    public bool Enabled { get; set; }

    /// <summary>Interval between runs.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Whether Entra ID is read (Microsoft Graph, application permission Application.Read.All).</summary>
    public bool CheckDirectory { get; set; } = true;

    /// <summary>OData filter selecting agent service principals in Entra ID.</summary>
    public string DirectoryFilter { get; set; } = "tags/any(t:t eq 'mcp-agent')";

    /// <summary>Gateways whose enforcement state is read through their admin API (read-only reconciler role).</summary>
    public List<GatewayEndpoint> Gateways { get; set; } = [];

    /// <summary>Whether directory tags are checked against each identity's governance and boundary tags (HI-03).</summary>
    public bool CheckTags { get; set; } = true;

    /// <summary>Prefix of the governance tags (<c>{prefix}registry-id:{agent id}</c>, environment, class, sponsor).</summary>
    public string TagPrefix { get; set; } = "mcp-";

    /// <summary>
    /// Whether agent identities are also read as cloud resources (Azure Resource Graph, ADR-0024): their resource
    /// group must be inside the boundary, their tags must match the registry and name a template (HI-03, ID-03).
    /// </summary>
    public bool CheckResources { get; set; }

    /// <summary>Subscriptions searched for agent identities; empty for every subscription the registry can read.</summary>
    public List<string> ResourceSubscriptions { get; set; } = [];

    /// <summary>Prefix of the agent identity resource groups; the rest of the name is the environment.</summary>
    public string BoundaryResourceGroupPrefix { get; set; } = "rg-agent-identities-";

    /// <summary>Name prefix of agent identities.</summary>
    public string ResourceNamePrefix { get; set; } = "id-agent-";

    /// <summary>How long a directory event waits before the run it triggers, so a burst of events causes one run.</summary>
    public TimeSpan DirectoryEventDelay { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// A gateway's admin API.
/// </summary>
public sealed class GatewayEndpoint
{
    /// <summary>Name used in drift reports (e.g. <c>mcp-gateway</c>, <c>llm-gateway</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Admin base URL (internal), e.g. <c>http://mcp-gateway-admin.mcp-gateway:8081</c>.</summary>
    public string AdminBaseUrl { get; set; } = string.Empty;

    /// <summary>Token scope for the gateway admin audience, e.g. <c>api://mcp-gateway-admin/.default</c>.</summary>
    public string Scope { get; set; } = string.Empty;
}

/// <summary>
/// Reads agent principals from the identity directory.
/// </summary>
public interface IDirectoryPrincipalSource
{
    /// <summary>
    /// Lists principals tagged as agents.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Principals.</returns>
    Task<IReadOnlyList<DirectoryPrincipal>> ListAgentPrincipalsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reads enforcement state from the gateways.
/// </summary>
public interface IGatewayStateSource
{
    /// <summary>
    /// Lists enforcement actions held by one gateway.
    /// </summary>
    /// <param name="gateway">Gateway.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Entries.</returns>
    Task<IReadOnlyList<EnforcementEntry>> ListAsync(GatewayEndpoint gateway, CancellationToken cancellationToken);
}

/// <summary>
/// Microsoft Graph directory source: service principals matching the configured filter (advanced query, paged).
/// </summary>
/// <param name="credential">Workload identity credential.</param>
/// <param name="options">Reconciliation options.</param>
public sealed class GraphDirectoryPrincipalSource(TokenCredential credential, IOptions<ReconciliationOptions> options) : IDirectoryPrincipalSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DirectoryPrincipal>> ListAgentPrincipalsAsync(CancellationToken cancellationToken)
    {
        using var graph = new GraphServiceClient(credential, ["https://graph.microsoft.com/.default"]);
        var page = await graph.ServicePrincipals.GetAsync(request =>
        {
            request.QueryParameters.Filter = options.Value.DirectoryFilter;
            request.QueryParameters.Select = ["id", "appId", "displayName", "accountEnabled", "tags"];
            request.QueryParameters.Count = true;
            request.Headers.Add("ConsistencyLevel", "eventual");
        }, cancellationToken);

        var principals = new List<DirectoryPrincipal>();
        while (page is not null)
        {
            principals.AddRange((page.Value ?? []).Select(p => new DirectoryPrincipal(p.Id!, p.AppId, p.DisplayName ?? p.Id!, p.AccountEnabled ?? false, p.Tags ?? [])));

            if (page.OdataNextLink is not { } next) break;
            page = await graph.ServicePrincipals.WithUrl(next).GetAsync(cancellationToken: cancellationToken);
        }

        return principals;
    }
}

/// <summary>
/// Gateway admin API source (GET <c>/admin/v1/enforcement</c> as the reconciler application).
/// </summary>
/// <param name="http">HTTP client.</param>
/// <param name="credential">Workload identity credential.</param>
public sealed class HttpGatewayStateSource(HttpClient http, TokenCredential credential) : IGatewayStateSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<EnforcementEntry>> ListAsync(GatewayEndpoint gateway, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext([gateway.Scope]), cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{gateway.AdminBaseUrl.TrimEnd('/')}/admin/v1/enforcement");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var actions = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return actions.EnumerateArray().Select(a => new EnforcementEntry(
            gateway.Name,
            a.TryGetProperty("agentId", out var agent) && agent.ValueKind == JsonValueKind.String ? agent.GetGuid() : null,
            a.GetProperty("level").ToString().ToLowerInvariant(),
            a.TryGetProperty("expiresAt", out var expires) && expires.ValueKind == JsonValueKind.String ? expires.GetDateTimeOffset() : null)).ToList();
    }
}
