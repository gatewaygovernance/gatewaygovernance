using Platform.Controls.Reporting;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Controls;

/// <summary>
/// Records the registry's effective-controls report in its hash-chained audit trail (ADR-0011 decision 7), as entity
/// type <see cref="EntityType"/>. Each record's "before" is the previous report, so the trail shows how the controls
/// changed between deployments; the trail export carries it to the SIEM.
/// </summary>
/// <param name="scopes">Scope factory (the database context is scoped).</param>
public sealed class ControlsAuditTrailPublisher(IServiceScopeFactory scopes) : IControlsReportPublisher
{
    /// <summary>Audit trail entity type of controls reports.</summary>
    public const string EntityType = "ControlsReport";

    /// <inheritdoc />
    public async Task PublishAsync(ControlsReport report, string reason, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        await db.RecordAsync(EntityType, report.Component, reason, report, cancellationToken);
    }
}
