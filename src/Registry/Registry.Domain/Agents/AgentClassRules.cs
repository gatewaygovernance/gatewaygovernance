using Registry.Domain.Common;

namespace Registry.Domain.Agents;

/// <summary>
/// Agent class is assigned by creation path, never self-declared (agent-class): the engineering pipeline produces
/// application agents and the low-code path produces enterprise agents.
/// </summary>
public static class AgentClassRules
{
    /// <summary>
    /// Returns the class a creation path assigns.
    /// </summary>
    /// <param name="createdVia">Creation path.</param>
    /// <returns>The class.</returns>
    public static AgentClass For(CreatedVia createdVia) =>
        createdVia == CreatedVia.LowCode ? AgentClass.Enterprise : AgentClass.Application;

    /// <summary>
    /// Returns whether a declared class contradicts the creation path.
    /// </summary>
    /// <param name="declared">Class supplied by the caller, if any.</param>
    /// <param name="createdVia">Creation path.</param>
    /// <returns><c>true</c> when a class is declared and differs from the assigned one.</returns>
    public static bool Contradicts(AgentClass? declared, CreatedVia createdVia) => declared is { } value && value != For(createdVia);

    /// <summary>
    /// Returns the class for a creation path, refusing a declared class that contradicts it while the rule is enforced.
    /// </summary>
    /// <param name="declared">Class supplied by the caller, if any (informational only while enforced).</param>
    /// <param name="createdVia">Creation path.</param>
    /// <param name="enforce">Whether the rule is enforced; when not, a declared class is kept as given.</param>
    /// <returns>The class.</returns>
    /// <exception cref="DomainRuleException">When enforced and <paramref name="declared"/> differs from the assigned class.</exception>
    public static AgentClass Resolve(AgentClass? declared, CreatedVia createdVia, bool enforce = true)
    {
        var assigned = For(createdVia);
        if (!enforce) return declared ?? assigned;
        if (Contradicts(declared, createdVia))
        {
            throw new DomainRuleException(
                "agent.class_mismatch",
                $"Agent class is assigned by creation path: {createdVia} agents are {assigned}, not {declared}.");
        }

        return assigned;
    }
}
