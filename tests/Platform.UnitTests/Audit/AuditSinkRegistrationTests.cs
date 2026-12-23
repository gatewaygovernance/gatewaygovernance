using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Platform.Audit;

namespace Platform.UnitTests.Audit;

/// <summary>
/// A fail-closed sink is a control (security audit 2026-11): outside Development and test hosts it refuses a transport
/// that loses events (process memory, an unreplicated Redis stream). A best-effort sink may use any transport.
/// </summary>
public sealed class AuditSinkRegistrationTests
{
    /// <summary>Production refuses a non-durable fail-closed sink.</summary>
    [Theory]
    [InlineData("InMemory")]
    [InlineData("Redis")]
    public void FailClosed_NonDurable_IsRefusedInProduction(string transport)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(Environments.Production, transport));
        Assert.Contains("durable transport", error.Message);
    }

    /// <summary>A host without an environment counts as production.</summary>
    [Fact]
    public void FailClosed_NonDurable_IsRefusedWithoutAnEnvironment()
    {
        Assert.Throws<InvalidOperationException>(() => Resolve(null, "InMemory"));
    }

    /// <summary>Development and test hosts may use the in-memory and Redis transports.</summary>
    [Theory]
    [InlineData("Development", "InMemory")]
    [InlineData("Development", "Redis")]
    [InlineData(AuditServiceCollectionExtensions.TestingEnvironment, "InMemory")]
    public void FailClosed_NonDurable_IsAllowedInDevelopmentAndTests(string environment, string transport)
    {
        Assert.NotNull(Resolve(environment, transport));
    }

    /// <summary>A best-effort sink may use a non-durable transport anywhere.</summary>
    [Fact]
    public void BestEffort_NonDurable_IsAllowedInProduction()
    {
        Assert.NotNull(Resolve(Environments.Production, "InMemory", failClosed: false));
    }

    /// <summary>
    /// Registers and resolves an <c>Audit</c> sink in a host of the given environment.
    /// </summary>
    private static EventSink Resolve(string? environment, string transport, bool failClosed = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Audit:Transport"] = transport,
            ["Audit:FailClosed"] = failClosed.ToString(),
            ["Audit:RedisConnectionString"] = "localhost:6379",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        if (environment is not null) services.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = environment });
        services.AddEventSink(configuration, "Audit");
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredKeyedService<EventSink>("Audit");
    }
}
