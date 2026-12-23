namespace Registry.Domain.Agents;

/// <summary>
/// An agent's identity in one environment (SP-01, ID-01, ADR-0012 decision 2): the registered environment plus a state
/// of its own, so production can be suspended without touching staging, and when the gateway last saw it.
/// </summary>
public sealed class AgentIdentity
{
    private AgentIdentity()
    {
    }

    /// <summary>Environment kind.</summary>
    public EnvironmentType EnvironmentType { get; private set; }

    /// <summary>Principal id the identity authenticates as.</summary>
    public string IdentityPrincipalId { get; private set; } = string.Empty;

    /// <summary>Gateway identity provider that vouches for it, if fixed.</summary>
    public string? IdentityProvider { get; private set; }

    /// <summary>What it authenticates with.</summary>
    public CredentialKind CredentialKind { get; private set; }

    /// <summary>Where it may run.</summary>
    public List<string> BoundaryTags { get; private set; } = [];

    /// <summary>Sponsor for this environment only, if different from the agent's.</summary>
    public Guid? SponsorOverrideId { get; private set; }

    /// <summary>Whether the identity may act.</summary>
    public IdentityState State { get; private set; }

    /// <summary>When the gateway last saw the identity, if ever.</summary>
    public DateTimeOffset? LastSeenAt { get; private set; }

    /// <summary>
    /// Creates an identity from its registration.
    /// </summary>
    /// <param name="environment">Registered environment.</param>
    /// <param name="state">Initial state: active at registration, suspended when added to a live agent.</param>
    /// <returns>The identity.</returns>
    public static AgentIdentity From(AgentEnvironment environment, IdentityState state = IdentityState.Active)
    {
        var identity = new AgentIdentity { EnvironmentType = environment.EnvironmentType, IdentityPrincipalId = environment.IdentityPrincipalId, State = state };
        identity.Apply(environment);
        return identity;
    }

    /// <summary>
    /// Returns whether a registration describes this identity (same environment and principal).
    /// </summary>
    /// <param name="environment">Registered environment.</param>
    /// <returns><c>true</c> when it does.</returns>
    public bool Is(AgentEnvironment environment) =>
        EnvironmentType == environment.EnvironmentType && IdentityPrincipalId == environment.IdentityPrincipalId;

    /// <summary>
    /// Takes the registration's details, keeping state and last-seen.
    /// </summary>
    /// <param name="environment">Registered environment.</param>
    /// <returns>This identity.</returns>
    public AgentIdentity Apply(AgentEnvironment environment)
    {
        IdentityProvider = environment.IdentityProvider;
        CredentialKind = environment.CredentialKind;
        BoundaryTags = [.. environment.Tags];
        SponsorOverrideId = environment.SponsorOverrideId;
        return this;
    }

    /// <summary>
    /// Returns the registration this identity was created from.
    /// </summary>
    /// <returns>The environment.</returns>
    public AgentEnvironment ToEnvironment() =>
        new(EnvironmentType, IdentityPrincipalId, IdentityProvider, CredentialKind, BoundaryTags, SponsorOverrideId);

    /// <summary>
    /// Removes the per-environment sponsor when it is the given person.
    /// </summary>
    /// <param name="personId">Person.</param>
    /// <returns><c>true</c> when it was removed.</returns>
    public bool ClearSponsorOverride(Guid personId)
    {
        if (SponsorOverrideId != personId) return false;
        SponsorOverrideId = null;
        return true;
    }

    /// <summary>
    /// Moves the last-seen time forward when it is at least <paramref name="granularity"/> newer.
    /// </summary>
    /// <param name="seenAt">When the identity was seen.</param>
    /// <param name="granularity">Smallest step recorded.</param>
    /// <returns><c>true</c> when it moved.</returns>
    public bool MarkSeen(DateTimeOffset seenAt, TimeSpan granularity)
    {
        if (LastSeenAt is { } last && seenAt - last < granularity) return false;
        LastSeenAt = seenAt;
        return true;
    }

    /// <summary>
    /// Changes the identity's state.
    /// </summary>
    /// <param name="state">New state.</param>
    /// <returns><c>true</c> when it changed.</returns>
    public bool SetState(IdentityState state)
    {
        if (State == state) return false;
        State = state;
        return true;
    }
}
