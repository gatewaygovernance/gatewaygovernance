using Gateway.Identity.Exchange;
using Gateway.TestSupport;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Identity;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Configuration-driven loading (3.5, MG-F06): the version-controlled YAML in <c>config/idp</c> builds every provider
/// with no code, and YAML lists concatenate across files.
/// </summary>
public sealed class IdentityConfigurationTests
{
    /// <summary>The shipped IdP configuration, under the shipped controls file, builds all five provider types and a valid exchange client.</summary>
    [Fact]
    public void ShippedConfiguration_BuildsAllProviders()
    {
        var configuration = new ConfigurationBuilder().AddYamlDirectory(RepositoryPaths.Resolve("config", "idp")).Build();
        var controls = TestControls.Shipped(PlatformIdentityServiceCollectionExtensions.TokenScopesControl);

        var registry = new ProviderHarness().Build(configuration, controls);
        var exchange = configuration.GetSection(TokenExchangeOptions.SectionName).Get<TokenExchangeOptions>()!;
        exchange.Validate();

        Assert.Equal(["entra-corporate", "keycloak-external", "partner-okta", "legacy-adfs", "legacy-saas"], registry.Providers.Select(p => p.ProviderId));
        Assert.Contains(registry.Providers, p => p.Formats.Contains(TokenFormat.Saml2) && p.Formats.Contains(TokenFormat.Jwt));
        Assert.Equal("keycloak-external", Assert.Single(exchange.Clients).SubjectProviderId);
    }

    /// <summary>Lists in several files are concatenated, so each IdP can live in its own file.</summary>
    [Fact]
    public void YamlLists_ConcatenateAcrossFiles()
    {
        var directory = Directory.CreateTempSubdirectory("gw-yaml-").FullName;
        File.WriteAllText(Path.Combine(directory, "a.yaml"), "identityProviders:\n  - id: one\n    roles: [actor]\n");
        File.WriteAllText(Path.Combine(directory, "b.yml"), "identityProviders:\n  - id: two\n    audiences: [x, y]\n");

        var configuration = new ConfigurationBuilder().AddYamlDirectory(directory).Build();

        Assert.Equal("one", configuration["IdentityProviders:0:id"]);
        Assert.Equal("actor", configuration["IdentityProviders:0:roles:0"]);
        Assert.Equal("two", configuration["IdentityProviders:1:id"]);
        Assert.Equal("y", configuration["IdentityProviders:1:audiences:1"]);
        Directory.Delete(directory, recursive: true);
    }

    /// <summary>A configured directory that does not exist stops startup.</summary>
    [Fact]
    public void MissingDirectory_Throws() =>
        Assert.Throws<DirectoryNotFoundException>(() => new ConfigurationBuilder().AddYamlDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).Build());
}
