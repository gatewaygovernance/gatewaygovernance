using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real Registry API in-process against a dedicated PostgreSQL database, with the given compliance profiles
/// active and header-based test authentication in place of JWT validation.
/// </summary>
/// <param name="connectionString">Connection string of the test database.</param>
/// <param name="profileIds">Compliance profiles to activate.</param>
/// <param name="overrides">Additional configuration overrides (e.g. messaging provider).</param>
/// <param name="services">Test service replacements.</param>
public sealed class RegistryApiFactory(
    string connectionString,
    IReadOnlyList<string> profileIds,
    IReadOnlyDictionary<string, string?>? overrides = null,
    Action<IServiceCollection>? services = null) : WebApplicationFactory<Program>
{
    /// <summary>
    /// Overrides configuration and authentication for testing.
    /// </summary>
    /// <param name="builder">Web host builder.</param>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Registry"] = connectionString,
                ["ComplianceProfiles:Directory"] = RepositoryPaths.ComplianceProfiles,
                ["Registry:ApplyMigrationsOnStartup"] = "true",
                ["Authentication:Authority"] = "http://localhost/not-used-in-tests",
                ["Messaging:Provider"] = "InMemory",
                ["Messaging:SubscriptionName"] = "registry-tests",
                ["AuditPipeline:Export:Transport"] = "None",
                ["AuditPipeline:QueryStore"] = "Postgres",
                ["Lifecycle:Enabled"] = "false",
            };
            for (var i = 0; i < profileIds.Count; i++)
            {
                settings[$"ComplianceProfiles:Active:{i}"] = profileIds[i];
            }

            foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
            {
                settings[key] = value;
            }

            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(collection =>
        {
            collection.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            services?.Invoke(collection);
        });
    }
}
