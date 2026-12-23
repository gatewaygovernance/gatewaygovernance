using System.Collections.Concurrent;
using Platform.Policy;
using Platform.Policy.Client;

namespace Gateway.TestSupport;

/// <summary>
/// Stands in for the registry: returns configured effective policies by principal, can simulate an outage, and counts
/// calls (to observe caching).
/// </summary>
public sealed class FakePolicyProvider : IPolicySource
{
    private readonly ConcurrentDictionary<string, EffectivePolicyDto> _policies = new();
    private int _calls;

    /// <summary>When set, every lookup fails as if the registry were down.</summary>
    public bool Down { get; set; }

    /// <summary>Number of lookups performed.</summary>
    public int Calls => _calls;

    /// <summary>
    /// Sets the policy for a principal.
    /// </summary>
    /// <param name="policy">Policy (keyed by its principal id).</param>
    public void Set(EffectivePolicyDto policy) => _policies[policy.PrincipalId] = policy;

    /// <inheritdoc />
    public Task<EffectivePolicyDto?> FetchAsync(string principalId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (Down) throw new PolicyUnavailableException("Simulated registry outage.");
        return Task.FromResult(_policies.GetValueOrDefault(principalId));
    }
}
