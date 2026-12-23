using Testcontainers.Redis;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Shared Redis container for tests that exercise the Redis Streams messaging transport.
/// </summary>
public sealed class RedisFixture : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:7-alpine").Build();

    /// <summary>Connection string of the running container.</summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>
    /// Starts the container.
    /// </summary>
    /// <returns>A task completing when Redis accepts connections.</returns>
    public Task InitializeAsync() => _container.StartAsync();

    /// <summary>
    /// Stops and removes the container.
    /// </summary>
    /// <returns>A task completing when the container is gone.</returns>
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
