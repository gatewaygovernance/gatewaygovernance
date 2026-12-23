using System.Net.Http.Headers;
using Azure.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Gateway.Inspection.Hooks;

/// <summary>
/// Authenticates guardrail calls with the gateway's own workload identity: <c>Guardrail.Api</c> accepts only a bearer
/// token carrying the <c>Guardrail.Inspect</c> role. The token is requested for <c>Inspection:Guardrail:Scope</c> from
/// the credential registered under <see cref="GuardrailInspectionHook.ClientName"/> (Azure workload or managed identity
/// by default). A token that cannot be obtained fails the call, which the hook treats as an unavailable guardrail.
/// </summary>
/// <param name="options">Inspection options.</param>
/// <param name="credential">The gateway's workload credential.</param>
public sealed class GuardrailTokenHandler(
    IOptions<InspectionOptions> options,
    [FromKeyedServices(GuardrailInspectionHook.ClientName)] TokenCredential credential) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        AccessToken token;
        try
        {
            token = await credential.GetTokenAsync(new TokenRequestContext([options.Value.Guardrail.Scope ?? string.Empty]), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new HttpRequestException("The guardrail token could not be obtained.", ex);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return await base.SendAsync(request, cancellationToken);
    }
}
