using Platform.Configuration.Hosting;
using Platform.Testing;
using Registry.Api.IntegrationTests.Infrastructure;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// The published OpenAPI description (docs/api/openapi/registry.json) matches the registry's endpoints.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class OpenApiTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?> { [PlatformOpenApi.EnabledKey] = "true" };

    /// <summary>The generated description equals the published one.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public Task PublishedDescription_IsCurrent() => OpenApiSnapshot.VerifyAsync(Factory.CreateClient(), "registry");
}
