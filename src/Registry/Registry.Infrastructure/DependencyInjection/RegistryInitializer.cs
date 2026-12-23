using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.DependencyInjection;

/// <summary>
/// Startup tasks that must complete before the registry serves requests.
/// </summary>
public static class RegistryInitializer
{
    /// <summary>
    /// Optionally applies migrations, forces compliance profiles to load (failing startup if they are invalid),
    /// and records the active profiles.
    /// </summary>
    /// <param name="services">Root service provider.</param>
    /// <param name="applyMigrations">Whether to migrate the database (development/test only; production uses a migration job).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task InitializeRegistryAsync(this IServiceProvider services, bool applyMigrations, CancellationToken cancellationToken = default)
    {
        _ = services.GetRequiredService<ComplianceContext>();

        await using var scope = services.CreateAsyncScope();
        if (applyMigrations)
        {
            await scope.ServiceProvider.GetRequiredService<RegistryDbContext>().Database.MigrateAsync(cancellationToken);
        }

        await scope.ServiceProvider.GetRequiredService<ComplianceProfileSynchronizer>().SynchronizeAsync(cancellationToken);
    }
}
