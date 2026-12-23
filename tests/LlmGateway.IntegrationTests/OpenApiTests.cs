using LlmGateway.IntegrationTests.Infrastructure;
using Platform.Configuration.Hosting;
using Platform.Testing;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// The published OpenAPI description (docs/api/openapi/llm-gateway.json) matches the gateway's endpoints.
/// </summary>
public sealed class OpenApiTests
{
    /// <summary>The generated description equals the published one.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task PublishedDescription_IsCurrent()
    {
        using var gateway = new LlmGatewayFactory(new Dictionary<string, string?> { [PlatformOpenApi.EnabledKey] = "true" });
        await OpenApiSnapshot.VerifyAsync(gateway.CreateClient(), "llm-gateway");
    }
}
