using Azure.Core;

namespace LlmGateway.Pipeline.Providers;

/// <summary>
/// Microsoft Entra tokens the gateway presents to Azure AI providers in place of a key (a binding's
/// <c>credential.scope</c>), obtained with the gateway's workload identity.
/// </summary>
/// <param name="credential">The gateway's credential.</param>
public sealed class ProviderTokens([Microsoft.Extensions.DependencyInjection.FromKeyedServices(ProviderTokens.CredentialKey)] TokenCredential credential)
{
    /// <summary>Service key of the credential.</summary>
    public const string CredentialKey = "llm-providers";

    /// <summary>
    /// Returns an access token for the scope.
    /// </summary>
    /// <param name="scope">Token scope (validated at startup against the Azure AI scopes).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The token.</returns>
    /// <exception cref="UpstreamException">When no token can be obtained (the binding cannot be used).</exception>
    public async Task<string> GetAsync(string scope, CancellationToken cancellationToken)
    {
        try
        {
            return (await credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken)).Token;
        }
        catch (Exception ex) when (ex is Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException or Azure.RequestFailedException)
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"No token for scope {scope}.", inner: ex);
        }
    }
}
