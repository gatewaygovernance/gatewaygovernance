using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Platform.Policy;
using Platform.Policy.Client.Auth;

namespace Platform.Policy.Client;

/// <summary>
/// Fetches effective policies from the registry's gateway API (MG-I01). Any failure other than "not registered"
/// (including an open circuit breaker) surfaces as <see cref="PolicyUnavailableException"/> so callers fail closed.
/// </summary>
/// <param name="httpClients">HTTP client factory (named client <see cref="ClientName"/>).</param>
/// <param name="tokens">Gateway token source.</param>
public sealed class RegistryPolicyClient(IHttpClientFactory httpClients, IRegistryTokenSource tokens) : IPolicySource
{
    /// <summary>Named HTTP client for the registry.</summary>
    public const string ClientName = "registry";

    /// <summary>JSON settings matching the registry wire format.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    /// <inheritdoc />
    public async Task<EffectivePolicyDto?> FetchAsync(string principalId, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/gateway/policies/{Uri.EscapeDataString(principalId)}");
            if (await tokens.GetTokenAsync(cancellationToken) is { } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await httpClients.CreateClient(ClientName).SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<EffectivePolicyDto>(Json, cancellationToken)
                   ?? throw new PolicyUnavailableException("The registry returned an empty policy.");
        }
        catch (Exception ex) when (ex is not PolicyUnavailableException && !cancellationToken.IsCancellationRequested)
        {
            throw new PolicyUnavailableException("The registry could not be reached.", ex);
        }
    }
}
