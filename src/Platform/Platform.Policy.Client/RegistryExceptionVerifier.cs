using System.Net.Http.Headers;
using System.Net.Http.Json;
using Platform.Controls.Model;
using Platform.Policy.Client.Auth;

namespace Platform.Policy.Client;

/// <summary>
/// Whether a gateway confirms its controls-file exceptions with the registry: only when policy comes from it.
/// </summary>
/// <param name="Enabled">Whether confirmation applies.</param>
public sealed record RegistryExceptionVerification(bool Enabled);

/// <summary>
/// Confirms a gateway's controls-file exceptions with the AI Registry (ADR-0011 decision 6), when policy comes from
/// the registry. Exceptions the registry does not confirm do not apply, so their controls run at the stricter mode.
/// </summary>
/// <param name="httpClients">HTTP client factory (the resilient registry client).</param>
/// <param name="tokens">Registry token source.</param>
/// <param name="verification">Whether confirmation applies.</param>
public sealed class RegistryExceptionVerifier(IHttpClientFactory httpClients, IRegistryTokenSource tokens, RegistryExceptionVerification verification) : IControlExceptionVerifier
{
    /// <inheritdoc />
    public bool IsEnabled => verification.Enabled;

    /// <inheritdoc />
    public async Task<IReadOnlySet<ExceptionClaim>> ConfirmAsync(IReadOnlyList<ExceptionClaim> claims, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/gateway/control-exceptions/confirm")
        {
            Content = JsonContent.Create(claims, options: RegistryPolicyClient.Json),
        };
        if (await tokens.GetTokenAsync(cancellationToken) is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await httpClients.CreateClient(RegistryPolicyClient.ClientName).SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var confirmed = await response.Content.ReadFromJsonAsync<List<ExceptionClaim>>(RegistryPolicyClient.Json, cancellationToken) ?? [];
        return confirmed.Intersect(claims).ToHashSet();
    }
}
