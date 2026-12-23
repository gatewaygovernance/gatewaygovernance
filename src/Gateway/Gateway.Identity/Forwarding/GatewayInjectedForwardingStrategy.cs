using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Logging;
using Platform.Policy;

namespace Gateway.Identity.Forwarding;

/// <summary>
/// <c>gateway-injected</c> (ID-07 default pattern): for a third-party target that cannot accept a federated token, the
/// gateway injects a credential it holds from the platform secret store. The agent never sees the credential, and
/// neither caller token nor the agent principal is sent to the third party. Every use is logged with the agent and
/// trace (SC-03); the value never is.
/// </summary>
/// <param name="secrets">Secret store.</param>
/// <param name="logger">Logger.</param>
public sealed class GatewayInjectedForwardingStrategy(ISecretStore secrets, ILogger<GatewayInjectedForwardingStrategy> logger) : ICredentialForwardingStrategy
{
    /// <summary>Catalog name of this strategy.</summary>
    public const string StrategyName = CredentialForwardingNames.GatewayInjected;

    /// <inheritdoc />
    public string Name => StrategyName;

    /// <inheritdoc />
    public async Task ApplyAsync(HttpRequestMessage request, CatalogServerDto server, ICatalogCapabilityDto? capability, GatewayContext context, CancellationToken cancellationToken)
    {
        var credential = server.InjectedCredential
                         ?? throw GatewayRejection.Unavailable(GatewayReasons.CredentialInjectionFailed, $"Server '{server.Key}' has no injected credential registered.");
        var value = await secrets.GetAsync(credential.SecretRef, cancellationToken);
        request.Headers.Remove(credential.HeaderName);
        if (!request.Headers.TryAddWithoutValidation(credential.HeaderName, credential.Scheme is null ? value : $"{credential.Scheme} {value}"))
        {
            throw GatewayRejection.Unavailable(GatewayReasons.CredentialInjectionFailed, $"Header '{credential.HeaderName}' cannot carry the credential for server '{server.Key}'.");
        }

        context.Items[InjectedCredentials.Item] = credential.SecretRef;
        logger.LogInformation(
            "Injected credential {SecretRef} for agent {AgentId} on server {ServerKey} (trace {TraceId}).",
            credential.SecretRef, context.Policy?.AgentId, server.Key, context.TraceId);
    }
}
