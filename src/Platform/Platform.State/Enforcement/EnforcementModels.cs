namespace Platform.State.Enforcement;

/// <summary>
/// Graduated enforcement levels exercisable per agent (agent-enforcement-levels). Ordered by severity.
/// </summary>
public enum EnforcementLevel
{
    /// <summary>No restriction beyond the contract.</summary>
    Normal = 0,

    /// <summary>Rate ceilings reduced; calls still allowed.</summary>
    Throttled = 1,

    /// <summary>All calls refused until lifted or expired (temporary).</summary>
    Suspended = 2,

    /// <summary>All calls refused (EP-01 kill switch) until explicitly lifted.</summary>
    Denied = 3,
}

/// <summary>
/// An enforcement action in force for one agent (or, with <see cref="AgentId"/> null, for all agents).
/// </summary>
/// <param name="AgentId">Agent id, or <c>null</c> for the global deny-all switch.</param>
/// <param name="Level">Level.</param>
/// <param name="Reason">Why the action was taken (for operators and audit).</param>
/// <param name="SetBy">Who (or which automatic rule) set it.</param>
/// <param name="SetAt">When it was set.</param>
/// <param name="ExpiresAt">When it lapses automatically, or <c>null</c> for no expiry.</param>
public sealed record EnforcementAction(
    Guid? AgentId,
    EnforcementLevel Level,
    string Reason,
    string SetBy,
    DateTimeOffset SetAt,
    DateTimeOffset? ExpiresAt)
{
    /// <summary>
    /// Returns whether the action is still in force.
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <returns><c>true</c> before expiry.</returns>
    public bool IsInForce(DateTimeOffset now) => ExpiresAt is null || now < ExpiresAt;
}

/// <summary>
/// Shared store of enforcement actions. Reads must reflect a change on every replica within seconds (EP-01: deny on
/// the next call).
/// </summary>
public interface IEnforcementStore
{
    /// <summary>
    /// Returns the effective action for an agent: the global switch when set, otherwise the agent's own action.
    /// </summary>
    /// <param name="agentId">Agent id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The action in force, or <c>null</c> when the agent is unrestricted.</returns>
    Task<EnforcementAction?> GetEffectiveAsync(Guid agentId, CancellationToken cancellationToken);

    /// <summary>
    /// Sets (or, with <see cref="EnforcementLevel.Normal"/>, clears) an action.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when stored and broadcast.</returns>
    Task SetAsync(EnforcementAction action, CancellationToken cancellationToken);

    /// <summary>
    /// Lists every action currently stored.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Actions.</returns>
    Task<IReadOnlyList<EnforcementAction>> ListAsync(CancellationToken cancellationToken);
}
