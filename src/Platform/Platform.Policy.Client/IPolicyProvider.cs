using Platform.Policy;

namespace Platform.Policy.Client;

/// <summary>
/// Supplies effective policies from the registry (the only source of allowlists, MG-I01).
/// </summary>
public interface IPolicyProvider
{
    /// <summary>
    /// Returns the effective policy for an agent identity principal.
    /// </summary>
    /// <param name="principalId">Actor principal id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The policy, or <c>null</c> when no registered agent owns the principal.</returns>
    /// <exception cref="PolicyUnavailableException">When the registry cannot be reached and no valid cached policy exists.</exception>
    Task<EffectivePolicyDto?> GetAsync(string principalId, CancellationToken cancellationToken);
}

/// <summary>
/// Raw source of effective policies (the registry). Callers use <see cref="IPolicyProvider"/>, which caches this source.
/// </summary>
public interface IPolicySource
{
    /// <summary>
    /// Fetches the effective policy for an agent identity principal directly from the source.
    /// </summary>
    /// <param name="principalId">Actor principal id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The policy, or <c>null</c> when no registered agent owns the principal.</returns>
    /// <exception cref="PolicyUnavailableException">When the source cannot be reached.</exception>
    Task<EffectivePolicyDto?> FetchAsync(string principalId, CancellationToken cancellationToken);
}

/// <summary>
/// Raised when policy cannot be obtained safely. The gateway fails closed on this (RG-N01).
/// </summary>
public sealed class PolicyUnavailableException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    /// <param name="message">Message.</param>
    /// <param name="inner">Underlying failure.</param>
    public PolicyUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
