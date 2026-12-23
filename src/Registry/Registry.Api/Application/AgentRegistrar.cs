using Registry.Api.Controls;
using Registry.Api.Mapping;
using Registry.Contracts.Agents;
using Registry.Domain.Agents;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application;

/// <summary>
/// Registers a new agent in Draft after validating its references and the class controls (RG-F01). Shared by the
/// registration endpoint and one-call onboarding.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="references">Reference validator.</param>
/// <param name="compliance">Active compliance settings.</param>
/// <param name="classControl">Agent class control.</param>
/// <param name="classCrossing">Class crossing control (class-limits).</param>
/// <param name="clock">Clock.</param>
public sealed class AgentRegistrar(
    RegistryDbContext db,
    AgentReferenceValidator references,
    ComplianceContext compliance,
    AgentClassControl classControl,
    ClassCrossingControl classCrossing,
    TimeProvider clock)
{
    /// <summary>
    /// Validates and adds the agent; the caller saves.
    /// </summary>
    /// <param name="request">Registration.</param>
    /// <param name="actor">Registering actor.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new agent, tracked but not saved.</returns>
    public async Task<Agent> AddAsync(AgentRequest request, string actor, CancellationToken cancellationToken)
    {
        var definition = request.ToDefinition();
        await references.ValidateAsync(definition, null, cancellationToken);
        classCrossing.Apply(request.ExternalKey, await references.ClassCrossingAsync(definition, compliance, cancellationToken));

        var agent = Agent.Register(request.ExternalKey, definition, compliance, clock.GetUtcNow(), classControl.Enforces(request.ExternalKey, definition), actor);
        db.Agents.Add(agent);
        return agent;
    }
}
