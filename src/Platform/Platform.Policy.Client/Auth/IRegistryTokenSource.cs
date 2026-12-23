namespace Platform.Policy.Client.Auth;

/// <summary>
/// Supplies the gateway's own access token for calling the registry.
/// </summary>
public interface IRegistryTokenSource
{
    /// <summary>
    /// Returns a valid access token, or <c>null</c> when no authentication is configured.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The token.</returns>
    Task<string?> GetTokenAsync(CancellationToken cancellationToken);
}
