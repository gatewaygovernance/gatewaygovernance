using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Registry.Domain.Catalog;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Enforcement;

/// <summary>
/// Consumes <c>tool-manifest-mismatch</c> from gateways (plan item 5.6, C7): withdraws the capability's attestation
/// (audited, raising <c>catalog-changed</c>) so the whole fleet stops exposing it, not just the gateway that noticed.
/// The payload's <c>kind</c> (<c>tool</c>, <c>prompt</c>, <c>resource</c>) defaults to <c>tool</c>; <c>toolName</c> carries
/// the capability name.
/// </summary>
/// <param name="scopes">Scope factory.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class ToolManifestMismatchHandler(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ToolManifestMismatchHandler> logger) : IIntegrationEventHandler
{
    /// <inheritdoc />
    public string Topic => IntegrationTopics.ToolManifestMismatch;

    /// <inheritdoc />
    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        var payload = JsonDocument.Parse(integrationEvent.Payload).RootElement;
        var serverKey = payload.GetProperty("serverKey").GetString()!;
        var toolName = payload.GetProperty("toolName").GetString()!;
        var kind = payload.TryGetProperty("kind", out var kindValue) && Enum.TryParse<CapabilityKind>(kindValue.GetString(), ignoreCase: true, out var parsed)
            ? parsed
            : CapabilityKind.Tool;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        var server = await db.McpServers.SingleOrDefaultAsync(s => s.Key == serverKey, cancellationToken);
        if (server is null || !server.FlagManifestMismatch(kind, toolName, payload.GetProperty("pinnedHash").GetString()!, clock.GetUtcNow())) return;

        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Withdrew attestation of {Kind} {Server}/{Name}: a gateway saw a changed manifest.", kind, serverKey, toolName);
    }
}
