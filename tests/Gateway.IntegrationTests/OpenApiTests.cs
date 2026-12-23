using Gateway.IntegrationTests.Infrastructure;
using Platform.Configuration.Hosting;
using Platform.Testing;

namespace Gateway.IntegrationTests;

/// <summary>
/// The published OpenAPI description (docs/api/openapi/mcp-gateway.json) matches the gateway's endpoints.
/// </summary>
public sealed class OpenApiTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { [PlatformOpenApi.EnabledKey] = "true" };

    /// <summary>The generated description equals the published one.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public Task PublishedDescription_IsCurrent() => OpenApiSnapshot.VerifyAsync(Gateway.CreateClient(), "mcp-gateway");
}
