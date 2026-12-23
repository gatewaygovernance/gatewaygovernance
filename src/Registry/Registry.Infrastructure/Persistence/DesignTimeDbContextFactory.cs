using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Registry.Infrastructure.Auditing;

namespace Registry.Infrastructure.Persistence;

/// <summary>
/// Lets <c>dotnet ef</c> create the context for migrations without starting the API.
/// The connection string is read from <c>REGISTRY_CONNECTION</c>, falling back to the local docker-compose database.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<RegistryDbContext>
{
    /// <summary>
    /// Creates a context for design-time tooling.
    /// </summary>
    /// <param name="args">Tool arguments (unused).</param>
    /// <returns>A configured context.</returns>
    public RegistryDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("REGISTRY_CONNECTION")
                               ?? "Host=localhost;Port=5432;Database=registry;Username=registry;Password=registry";
        var options = new DbContextOptionsBuilder<RegistryDbContext>().UseNpgsql(connectionString).Options;
        return new RegistryDbContext(options, new SystemAuditActor(), TimeProvider.System);
    }
}
