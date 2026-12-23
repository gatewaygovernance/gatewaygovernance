using Azure.Core;
using Npgsql;

namespace Platform.Connections;

/// <summary>
/// Builds PostgreSQL data sources. A connection string with no password to Azure Database for PostgreSQL
/// authenticates with Microsoft Entra: the password is the workload identity's access token, refreshed before it
/// expires. Any other connection string is used as given.
/// </summary>
public static class PostgresDataSources
{
    /// <summary>Token scope for Azure Database for PostgreSQL.</summary>
    public const string Scope = "https://ossrdbms-aad.database.windows.net/.default";

    private const string AzureHostSuffix = ".postgres.database.azure.com";

    /// <summary>
    /// Builds a data source.
    /// </summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="credential">Credential for Entra authentication; defaults to <see cref="WorkloadCredential.Shared"/>.</param>
    /// <returns>The data source.</returns>
    public static NpgsqlDataSource Create(string connectionString, TokenCredential? credential = null)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        if (UsesEntra(builder.ConnectionStringBuilder))
        {
            var tokens = credential ?? WorkloadCredential.Shared;
            builder.UsePeriodicPasswordProvider(
                async (_, cancellationToken) => (await tokens.GetTokenAsync(new TokenRequestContext([Scope]), cancellationToken)).Token,
                TimeSpan.FromMinutes(30),
                TimeSpan.FromSeconds(10));
        }

        return builder.Build();
    }

    /// <summary>
    /// Whether the connection authenticates with Entra: no password, and an Azure Database for PostgreSQL host.
    /// </summary>
    /// <param name="connection">Parsed connection string.</param>
    /// <returns><c>true</c> for Entra authentication.</returns>
    public static bool UsesEntra(NpgsqlConnectionStringBuilder connection) =>
        string.IsNullOrEmpty(connection.Password)
        && connection.Host is { Length: > 0 } host
        && host.Split(',').All(h => h.Trim().Split(':')[0].EndsWith(AzureHostSuffix, StringComparison.OrdinalIgnoreCase));
}
