using Gateway.TestSupport;
using Microsoft.Extensions.Configuration;
using Platform.Controls;
using Platform.Identity;
using Platform.Identity.Providers;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Builds real providers from configuration against stubbed metadata and a manual clock.
/// </summary>
public sealed class ProviderHarness
{
    /// <summary>Stub serving metadata.</summary>
    public StubHttpHandler Metadata { get; } = new();

    /// <summary>Controllable clock.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>
    /// Builds a registry from <c>IdentityProviders</c> settings.
    /// </summary>
    /// <param name="settings">Flat settings (keys under <c>IdentityProviders</c>).</param>
    /// <param name="extraTypes">Additional provider types (plugins).</param>
    /// <returns>The registry.</returns>
    public IdentityProviderRegistry Build(IDictionary<string, string?> settings, params IIdentityProviderType[] extraTypes)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return Build(configuration, extraTypes);
    }

    /// <summary>
    /// Builds a registry from a configuration root.
    /// </summary>
    /// <param name="configuration">Configuration containing <c>IdentityProviders</c>.</param>
    /// <param name="extraTypes">Additional provider types (plugins).</param>
    /// <returns>The registry.</returns>
    public IdentityProviderRegistry Build(IConfiguration configuration, params IIdentityProviderType[] extraTypes) => Build(configuration, null, extraTypes);

    /// <summary>
    /// Builds a registry from a configuration root under the given gateway controls.
    /// </summary>
    /// <param name="configuration">Configuration containing <c>IdentityProviders</c>.</param>
    /// <param name="controls">Gateway controls (token-scopes modes), or <c>null</c> for the deprecated per-provider flag.</param>
    /// <param name="extraTypes">Additional provider types (plugins).</param>
    /// <returns>The registry.</returns>
    public IdentityProviderRegistry Build(IConfiguration configuration, IControls? controls, params IIdentityProviderType[] extraTypes) =>
        new(IdentityProviderFactory.Create(
            configuration.GetSection(IdentityProviderOptions.SectionName),
            new IdentityProviderTypeRegistry(IdentityProviderTypeRegistry.BuiltIn.Concat(extraTypes)),
            () => new HttpClient(Metadata, disposeHandler: false),
            Clock,
            controls));

    /// <summary>
    /// Settings for one provider at index 0.
    /// </summary>
    /// <param name="type">Provider type.</param>
    /// <param name="role">Trusted role.</param>
    /// <param name="extra">Type-specific settings (keys relative to the provider entry).</param>
    /// <returns>Flat settings.</returns>
    public static Dictionary<string, string?> One(string type, string role, IDictionary<string, string?> extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["IdentityProviders:0:Id"] = $"{type}-provider",
            ["IdentityProviders:0:Type"] = type,
            ["IdentityProviders:0:Audiences:0"] = TestDefaults.Audience,
            ["IdentityProviders:0:Roles:0"] = role,
            ["IdentityProviders:0:AllowUnscopedTokens"] = "true",
        };
        foreach (var (key, value) in extra) settings[$"IdentityProviders:0:{key}"] = value;
        return settings;
    }

    /// <summary>
    /// Validates a subject token.
    /// </summary>
    /// <param name="registry">Registry.</param>
    /// <param name="token">Token.</param>
    /// <param name="environment">Expected environment.</param>
    /// <returns>The identity.</returns>
    public static Task<ValidatedIdentity> Subject(IdentityProviderRegistry registry, string token, string? environment = "prod") =>
        registry.ValidateAsync(token, new TokenValidationContext(TokenRole.Subject, environment), CancellationToken.None);
}
