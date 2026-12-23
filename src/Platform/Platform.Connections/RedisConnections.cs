using Azure.Core;
using StackExchange.Redis;

namespace Platform.Connections;

/// <summary>
/// Connects to Redis. A connection string with no password to Azure Managed Redis or Azure Cache for Redis
/// authenticates with Microsoft Entra (the workload identity), and the token is renewed on open connections before it
/// expires; any other connection string is used as given.
/// </summary>
public static class RedisConnections
{
    private static readonly string[] AzureHostSuffixes = [".redis.azure.net", ".redis.cache.windows.net"];

    /// <summary>
    /// Connects synchronously (for lazily created, process-wide multiplexers).
    /// </summary>
    /// <param name="connectionString">StackExchange.Redis connection string.</param>
    /// <param name="credential">Credential for Entra authentication; defaults to <see cref="WorkloadCredential.Shared"/>.</param>
    /// <returns>The multiplexer.</returns>
    public static ConnectionMultiplexer Connect(string connectionString, TokenCredential? credential = null) =>
        ConnectAsync(connectionString, credential).GetAwaiter().GetResult();

    /// <summary>
    /// Connects.
    /// </summary>
    /// <param name="connectionString">StackExchange.Redis connection string.</param>
    /// <param name="credential">Credential for Entra authentication; defaults to <see cref="WorkloadCredential.Shared"/>.</param>
    /// <returns>The multiplexer.</returns>
    public static async Task<ConnectionMultiplexer> ConnectAsync(string connectionString, TokenCredential? credential = null) =>
        await ConnectionMultiplexer.ConnectAsync(await OptionsAsync(connectionString, credential));

    /// <summary>
    /// Parses the connection string and, when it uses Entra authentication, configures the token.
    /// </summary>
    /// <param name="connectionString">StackExchange.Redis connection string.</param>
    /// <param name="credential">Credential; defaults to <see cref="WorkloadCredential.Shared"/>.</param>
    /// <returns>Connection options.</returns>
    public static async Task<ConfigurationOptions> OptionsAsync(string connectionString, TokenCredential? credential = null)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        if (UsesEntra(options)) await options.ConfigureForAzureWithTokenCredentialAsync(credential ?? WorkloadCredential.Shared);
        return options;
    }

    /// <summary>
    /// Whether the options authenticate with Entra: no password, and every endpoint an Azure Redis host.
    /// </summary>
    /// <param name="options">Connection options.</param>
    /// <returns><c>true</c> for Entra authentication.</returns>
    public static bool UsesEntra(ConfigurationOptions options) =>
        string.IsNullOrEmpty(options.Password) && options.EndPoints.Count > 0 && options.EndPoints.All(IsAzureHost);

    private static bool IsAzureHost(System.Net.EndPoint endpoint) =>
        endpoint is System.Net.DnsEndPoint dns && AzureHostSuffixes.Any(s => dns.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase));
}
