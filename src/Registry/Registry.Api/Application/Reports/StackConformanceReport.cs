using Microsoft.EntityFrameworkCore;
using Registry.Api.Controls;
using Registry.Api.Mapping;
using Registry.Contracts.Catalog;
using Registry.Domain.Catalog;
using Registry.Infrastructure.Persistence;
using ContractServerStatus = Registry.Contracts.Catalog.ServerStatus;
using DomainServerStatus = Registry.Domain.Catalog.ServerStatus;

namespace Registry.Api.Application.Reports;

/// <summary>
/// The stack conformance report (MS-A03, ADR-0013): every server that is not retired, with its declared stack, its
/// result against the approved-stack policy, the reasons, its legacy sunset, its manifest signer, whether the
/// effective policy routes it under the current controls, and the operations fields an active server lacks (MS-O02).
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="stack">Approved-stack and signing rules.</param>
/// <param name="clock">Time source.</param>
public sealed class StackConformanceReport(RegistryDbContext db, StackConformanceControl stack, TimeProvider clock)
{
    /// <summary>
    /// Builds the report.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One row per server, ordered by key.</returns>
    public async Task<IReadOnlyList<StackConformanceDto>> BuildAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var servers = await db.McpServers.AsNoTracking().Where(s => s.Status != DomainServerStatus.Retired).OrderBy(s => s.Key).ToListAsync(cancellationToken);
        return servers.Select(s =>
            {
                var conformance = stack.Evaluate(s, now);
                return new StackConformanceDto(
                    s.Key, EnumMapper.Map<ContractServerStatus>(s.Status), CatalogMapper.StackDto(s.Stack), Label(conformance.Result), conformance.Reasons,
                    conformance.SunsetOn, s.SignatureKeyId, stack.Violations(s, now).Count == 0, MissingOperations(s));
            })
            .ToList();
    }

    /// <summary>
    /// Builds the agent runtime part (AR-A01): every agent that is not retired, with its runtime and result.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One row per agent, ordered by external key.</returns>
    public async Task<IReadOnlyList<AgentRuntimeConformanceDto>> BuildAgentsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var agents = await db.Agents.AsNoTracking().Where(a => a.LifecycleState != Domain.Agents.LifecycleState.Retired).OrderBy(a => a.ExternalKey).ToListAsync(cancellationToken);
        return agents.Select(a =>
            {
                var conformance = stack.EvaluateAgent(a, now);
                return new AgentRuntimeConformanceDto(a.ExternalKey, CatalogMapper.StackDto(a.Runtime), Label(conformance.Result), conformance.Reasons, conformance.SunsetOn);
            })
            .ToList();
    }

    /// <summary>
    /// Returns the operations fields an active server lacks.
    /// </summary>
    private static IReadOnlyList<string> MissingOperations(McpServer server) =>
        server.Status != DomainServerStatus.Active
            ? []
            : new[] { server.Operations?.RunbookUrl is null ? "runbookUrl" : null, server.Operations?.OnCall is null ? "onCall" : null }.OfType<string>().ToList();

    /// <summary>
    /// Returns the kebab-case result name.
    /// </summary>
    private static string Label(StackResult result) => result switch
    {
        StackResult.NonConforming => "non-conforming",
        StackResult.ProtocolRefused => "protocol-refused",
        _ => result.ToString().ToLowerInvariant(),
    };
}
