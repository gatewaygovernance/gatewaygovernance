using System.Net.Http.Headers;
using Azure.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// Authenticates guardrail service calls with the gateway's own workload identity, as the registry clients do:
/// <c>Guardrail.Api</c> accepts only a bearer token carrying the <c>Guardrail.Inspect</c> role. The token is requested
/// for <c>Inspection:Guardrail:Scope</c> from the credential registered under <see cref="ServiceGuardrail.ClientName"/>
/// (Azure workload or managed identity by default). A token that cannot be obtained fails the call, which the gateway
/// treats as an unavailable guardrail.
/// </summary>
/// <param name="options">Inspection options.</param>
/// <param name="credential">The gateway's workload credential.</param>
public sealed class GuardrailTokenHandler(
    IOptions<LlmInspectionOptions> options,
    [FromKeyedServices(ServiceGuardrail.ClientName)] TokenCredential credential) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext([options.Value.Guardrail.Scope ?? string.Empty]), cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return await base.SendAsync(request, cancellationToken);
    }
}
