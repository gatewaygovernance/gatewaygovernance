using Observability.Tests.Infrastructure;
using Platform.Configuration.Hosting;
using Platform.Testing;

namespace Observability.Tests;

/// <summary>
/// The published OpenAPI description (docs/api/openapi/control-plane.json) matches the control plane's endpoints.
/// </summary>
public sealed class OpenApiTests
{
    /// <summary>The generated description equals the published one.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task PublishedDescription_IsCurrent()
    {
        await using var host = new ObservabilityHost(new Dictionary<string, string?> { [PlatformOpenApi.EnabledKey] = "true" });
        await OpenApiSnapshot.VerifyAsync(host.CreateClient(), "control-plane");
    }
}
