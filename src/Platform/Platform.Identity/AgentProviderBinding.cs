using Platform.Identity.Providers;
using Platform.Policy;

namespace Platform.Identity;

/// <summary>
/// Binds an agent's policy to the identity provider that vouches for its principal (ADR-0012). Policies are found by
/// principal id alone, and a principal id is unique only within its provider: without this check a second provider
/// trusted for agents could mint a token whose principal equals a registered agent's and receive that agent's policy.
/// Every enforcement point applies this one rule and treats a mismatch as an unregistered agent.
/// </summary>
public static class AgentProviderBinding
{
    /// <summary>
    /// Whether a policy found for a validated actor's principal belongs to that actor.
    /// </summary>
    /// <param name="policy">The policy found for the principal.</param>
    /// <param name="actorProviderId">Provider that validated the actor token.</param>
    /// <param name="providers">The trusted providers.</param>
    /// <returns><c>true</c> when the policy's provider is the actor's, or none is recorded and only one provider is trusted for agents.</returns>
    public static bool Binds(EffectivePolicyDto policy, string actorProviderId, IdentityProviderRegistry providers) =>
        Binds(policy.IdentityProvider, actorProviderId, providers.Providers.Count(p => p.Roles.Contains(TokenRole.Actor)));

    /// <summary>
    /// The rule itself: a recorded provider must be the actor's; with none recorded, the principal is accepted only when
    /// exactly one provider is trusted for agents, so no other provider can have minted it.
    /// </summary>
    /// <param name="registeredProvider">Provider the registry records for the principal, or <c>null</c>.</param>
    /// <param name="actorProviderId">Provider that validated the actor token.</param>
    /// <param name="actorProviderCount">Number of providers trusted for the actor role.</param>
    /// <returns>Whether the policy belongs to the actor.</returns>
    public static bool Binds(string? registeredProvider, string actorProviderId, int actorProviderCount) =>
        registeredProvider is not null
            ? string.Equals(registeredProvider, actorProviderId, StringComparison.Ordinal)
            : actorProviderCount == 1;
}
