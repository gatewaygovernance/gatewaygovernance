using Gateway.TestSupport;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Base class: starts a test backend and a gateway per test class, and registers a default active claims agent.
/// </summary>
public abstract class GatewayTestBase : IAsyncLifetime
{
    /// <summary>Principal of the default registered agent.</summary>
    protected const string AgentPrincipal = "spn-claims-agent";

    /// <summary>The test backend.</summary>
    protected TestBackend Backend { get; private set; } = null!;

    /// <summary>The gateway under test.</summary>
    protected TestGatewayFactory Gateway { get; private set; } = null!;

    /// <summary>Extra gateway configuration.</summary>
    protected virtual IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>();

    /// <summary>
    /// Starts the backend and gateway.
    /// </summary>
    /// <returns>A task completing when both are running.</returns>
    public async Task InitializeAsync()
    {
        Backend = await TestBackend.StartAsync();
        Gateway = new TestGatewayFactory(Backend, Overrides);
        Gateway.Policies.Set(TestPolicies.ClaimsAgent(AgentPrincipal));
        _ = Gateway.Server;
    }

    /// <summary>
    /// Stops the gateway and backend.
    /// </summary>
    /// <returns>A task completing when both are stopped.</returns>
    public async Task DisposeAsync()
    {
        await Gateway.DisposeAsync();
        await Backend.DisposeAsync();
    }

    /// <summary>
    /// Returns an initialized client for the default agent.
    /// </summary>
    /// <param name="persona">Human persona.</param>
    /// <returns>The client.</returns>
    protected async Task<McpTestClient> InitializedAgentAsync(string persona = TestPolicies.Persona)
    {
        var client = Gateway.Agent(AgentPrincipal, persona);
        await client.InitializeAsync();
        return client;
    }
}
