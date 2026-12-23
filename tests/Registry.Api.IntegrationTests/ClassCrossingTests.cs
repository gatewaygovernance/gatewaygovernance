using System.Net;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// class-limits through the API: a low-code (enterprise) agent at tier 3 with regulated data is refused at registration; the
/// same agent from the engineering pipeline is accepted.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ClassCrossingTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The enterprise class is bounded; the application class is not.</summary>
    [Fact]
    public async Task EnterpriseAgent_CannotCrossItsClass()
    {
        var editor = As(TestUsers.Editor);
        var sponsor = await editor.CreatePersonAsync("sponsor-class@example.test");
        var theme = await editor.CreateThemeAsync("Theme class");
        var vendor = await editor.CreateVendorAsync("Vendor class", "baa");
        var request = RegistryApiDriver.AgentRequestFor("agent-class", sponsor.Id, theme.Id, vendor.Id, "phi", 3);

        var refused = await editor.SendAsync(HttpMethod.Post, "/v1/agents", request with { CreatedVia = CreatedVia.LowCode, Class = null });
        var body = await refused.Content.ReadAsStringAsync();
        var accepted = await editor.SendAsync(HttpMethod.Post, "/v1/agents", request);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("class.enterprise_tier", body, StringComparison.Ordinal);
        Assert.Contains("class.enterprise_regulated_data", body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }
}
