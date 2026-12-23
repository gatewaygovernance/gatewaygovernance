using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Messaging;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Enforcement;

/// <summary>
/// Mirrors gateway enforcement changes into the registry's audited store. Delivery is at-least-once, so the message id
/// is the primary key and duplicates are ignored.
/// </summary>
/// <param name="scopes">Scope factory (one context per message).</param>
public sealed class EnforcementChangedHandler(IServiceScopeFactory scopes) : IIntegrationEventHandler
{
    /// <inheritdoc />
    public string Topic => IntegrationTopics.EnforcementChanged;

    /// <inheritdoc />
    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        if (await db.EnforcementRecords.AnyAsync(r => r.Id == integrationEvent.Id, cancellationToken)) return;

        var payload = JsonDocument.Parse(integrationEvent.Payload).RootElement;
        db.EnforcementRecords.Add(EnforcementRecord.From(
            integrationEvent.Id,
            payload.TryGetProperty("agentId", out var agent) && agent.ValueKind == JsonValueKind.String ? agent.GetGuid() : null,
            payload.GetProperty("level").ToString(),
            payload.GetProperty("reason").GetString() ?? string.Empty,
            payload.GetProperty("setBy").GetString() ?? "unknown",
            payload.GetProperty("setAt").GetDateTimeOffset(),
            payload.TryGetProperty("expiresAt", out var expires) && expires.ValueKind == JsonValueKind.String ? expires.GetDateTimeOffset() : null));
        await db.SaveChangesAsync(cancellationToken);
    }
}
