using Npgsql;
using Platform.Connections;
using StackExchange.Redis;

namespace Platform.UnitTests.Connections;

/// <summary>
/// Entra authentication for Redis and PostgreSQL: used only for a connection string with no password to an Azure host,
/// with the workload identity's token in place of the password.
/// </summary>
public sealed class ConnectionTests
{
    /// <summary>Only password-less connection strings to Azure Redis hosts use Entra.</summary>
    /// <param name="connectionString">Connection string.</param>
    /// <param name="entra">Whether Entra authentication applies.</param>
    [Theory]
    [InlineData("gg-redis.eastus2.redis.azure.net:10000,ssl=true", true)]
    [InlineData("gg-cache.redis.cache.windows.net:6380,ssl=true", true)]
    [InlineData("gg-redis.eastus2.redis.azure.net:10000,ssl=true,password=key", false)]
    [InlineData("localhost:6379", false)]
    [InlineData("gg-redis.eastus2.redis.azure.net:10000,localhost:6379", false)]
    public void Redis_UsesEntraOnlyWithoutAPasswordOnAzure(string connectionString, bool entra) =>
        Assert.Equal(entra, RedisConnections.UsesEntra(ConfigurationOptions.Parse(connectionString)));

    /// <summary>An Entra connection signs in as the identity's object id with its token.</summary>
    [Fact]
    public async Task Redis_SignsInWithTheWorkloadToken()
    {
        var credential = new FakeCredential();

        var options = await RedisConnections.OptionsAsync("gg-redis.eastus2.redis.azure.net:10000,ssl=true", credential);

        Assert.Equal(FakeCredential.ObjectId, options.User);
        Assert.Equal(credential.Token, options.Password);
        Assert.Contains(credential.Scopes, s => s.StartsWith("https://redis.azure.com", StringComparison.Ordinal));
    }

    /// <summary>Only password-less connection strings to Azure Database for PostgreSQL hosts use Entra.</summary>
    /// <param name="connectionString">Connection string.</param>
    /// <param name="entra">Whether Entra authentication applies.</param>
    [Theory]
    [InlineData("Host=gg-pg.postgres.database.azure.com;Database=registry;Username=gg-registry-id;SslMode=VerifyFull", true)]
    [InlineData("Host=gg-pg.postgres.database.azure.com;Database=registry;Username=app;Password=secret", false)]
    [InlineData("Host=localhost;Database=registry;Username=app", false)]
    [InlineData("Host=gg-pg.postgres.database.azure.com,localhost;Database=registry;Username=app", false)]
    public void Postgres_UsesEntraOnlyWithoutAPasswordOnAzure(string connectionString, bool entra) =>
        Assert.Equal(entra, PostgresDataSources.UsesEntra(new NpgsqlConnectionStringBuilder(connectionString)));

    /// <summary>An Entra data source asks the identity for a database token.</summary>
    [Fact]
    public async Task Postgres_AsksForADatabaseToken()
    {
        var credential = new FakeCredential();

        await using var dataSource = PostgresDataSources.Create("Host=gg-pg.postgres.database.azure.com;Database=registry;Username=gg-registry-id", credential);

        for (var i = 0; i < 50 && credential.Scopes.Count == 0; i++) await Task.Delay(20);
        lock (credential.Scopes) Assert.Equal([PostgresDataSources.Scope], credential.Scopes.Distinct());
    }
}
