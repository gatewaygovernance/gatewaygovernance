using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Extensions.Options;

namespace Registry.Infrastructure.Reconciliation;

/// <summary>
/// An agent identity as the cloud holds it (ADR-0024): a user-assigned managed identity with its resource group and
/// resource tags.
/// </summary>
/// <param name="ResourceId">Resource id.</param>
/// <param name="Name">Resource name.</param>
/// <param name="ResourceGroup">Resource group.</param>
/// <param name="PrincipalId">Object id of its service principal.</param>
/// <param name="Tags">Resource tags.</param>
public sealed record ResourceIdentity(string ResourceId, string Name, string ResourceGroup, string PrincipalId, IReadOnlyDictionary<string, string> Tags);

/// <summary>
/// Reads the agent identities that exist as cloud resources, wherever they are, so identities outside the boundary
/// are found too (HI-03).
/// </summary>
public interface IResourceIdentitySource
{
    /// <summary>
    /// Lists every managed identity that carries an agent tag or the agent name prefix.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The identities.</returns>
    Task<IReadOnlyList<ResourceIdentity>> ListAgentIdentitiesAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reads agent identities through Azure Resource Graph with the registry's own identity, which needs Reader on the
/// subscriptions (or management group) that may hold them.
/// </summary>
/// <param name="http">HTTP client.</param>
/// <param name="credential">The registry's workload identity.</param>
/// <param name="options">Reconciliation settings.</param>
public sealed class ResourceGraphIdentitySource(HttpClient http, TokenCredential credential, IOptions<ReconciliationOptions> options) : IResourceIdentitySource
{
    /// <summary>Resource Graph endpoint.</summary>
    public const string Endpoint = "https://management.azure.com/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01";

    /// <summary>Token scope of Azure Resource Manager.</summary>
    public const string Scope = "https://management.azure.com/.default";

    /// <summary>Most pages read in one run, so a runaway result cannot hold the run.</summary>
    public const int MaxPages = 50;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResourceIdentity>> ListAgentIdentitiesAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var token = await credential.GetTokenAsync(new TokenRequestContext([Scope]), cancellationToken);
        var query = $"""
            resources
            | where type =~ 'microsoft.managedidentity/userassignedidentities'
            | where name startswith '{settings.ResourceNamePrefix}' or isnotempty(tags['{settings.TagPrefix}registry-id']) or isnotempty(tags['{settings.TagPrefix}class'])
            | project id, name, resourceGroup, principalId = tostring(properties.principalId), tags
            """;
        var identities = new List<ResourceIdentity>();
        string? skipToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var body = new JsonObject
            {
                ["query"] = query,
                ["options"] = new JsonObject { ["resultFormat"] = "objectArray", ["$skipToken"] = skipToken },
            };
            if (settings.ResourceSubscriptions.Count > 0) body["subscriptions"] = new JsonArray([.. settings.ResourceSubscriptions.Select(s => (JsonNode)s)]);
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            identities.AddRange(result.GetProperty("data").EnumerateArray().Select(Read));
            skipToken = result.TryGetProperty("$skipToken", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (skipToken is null) return identities;
        }

        throw new InvalidOperationException($"Resource Graph returned more than {MaxPages} pages of agent identities.");
    }

    /// <summary>
    /// Reads one row.
    /// </summary>
    private static ResourceIdentity Read(JsonElement row) => new(
        row.GetProperty("id").GetString()!,
        row.GetProperty("name").GetString()!,
        row.GetProperty("resourceGroup").GetString()!,
        row.TryGetProperty("principalId", out var principal) ? principal.GetString() ?? string.Empty : string.Empty,
        row.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object
            ? tags.EnumerateObject().ToDictionary(t => t.Name, t => t.Value.ToString(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
}
