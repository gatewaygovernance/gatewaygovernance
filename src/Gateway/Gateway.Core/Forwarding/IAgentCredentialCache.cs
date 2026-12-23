namespace Gateway.Core.Forwarding;

/// <summary>
/// A process-local cache of credentials obtained on an agent's behalf (e.g. exchanged tokens). Enforcement evicts an
/// agent's entries when it is suspended or denied, so no credential outlives the decision on any replica that sees it.
/// </summary>
public interface IAgentCredentialCache
{
    /// <summary>
    /// Removes every cached credential obtained for an agent.
    /// </summary>
    /// <param name="agentId">Registry agent id.</param>
    void EvictAgent(Guid agentId);

    /// <summary>
    /// Removes every cached credential (global deny-all).
    /// </summary>
    void Clear();
}
