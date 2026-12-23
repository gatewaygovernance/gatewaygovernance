namespace Gateway.Core.Forwarding;

/// <summary>
/// How a request that used an injected credential is marked, so its audit event names the credential (by its secret
/// reference, never its value) and the secret store's access log can be joined to the agent and trace (SC-03).
/// </summary>
public static class InjectedCredentials
{
    /// <summary>Request item holding the secret reference used.</summary>
    public const string Item = "gateway.injected-credential";

    /// <summary>Credential kind on the audit event.</summary>
    public const string Kind = "gateway-injected";
}

/// <summary>
/// Source of third-party credentials the gateway injects on behalf of agents (ID-07). Values come from the platform
/// secret store (mounted by the cluster's existing secret sync, SC-N01) and are held in memory only.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// Returns the current value of a secret.
    /// </summary>
    /// <param name="secretRef">Secret reference registered for the server.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The secret value.</returns>
    /// <exception cref="Errors.GatewayRejection">When the secret is unavailable (fail closed).</exception>
    ValueTask<string> GetAsync(string secretRef, CancellationToken cancellationToken);
}
