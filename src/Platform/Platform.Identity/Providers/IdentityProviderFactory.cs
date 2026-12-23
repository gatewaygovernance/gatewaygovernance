using Microsoft.Extensions.Configuration;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Identity.Providers.Scopes;

namespace Platform.Identity.Providers;

/// <summary>
/// Builds providers from the <c>IdentityProviders</c> configuration list. Incomplete, insecure, duplicate or
/// unknown-type entries fail startup rather than being ignored. Every provider is wrapped so its required scopes are
/// enforced on every token (token-scopes), in the mode the controls file sets for that provider.
/// </summary>
public static class IdentityProviderFactory
{
    /// <summary>
    /// Creates a provider for every configured entry.
    /// </summary>
    /// <param name="section">The <c>IdentityProviders</c> section.</param>
    /// <param name="types">Available provider types.</param>
    /// <param name="metadataClient">Creates metadata HTTP clients.</param>
    /// <param name="clock">Time source.</param>
    /// <param name="controls">The gateway's controls; without them token-scopes is enforced unless <c>AllowUnscopedTokens</c> is set.</param>
    /// <returns>The providers.</returns>
    /// <exception cref="InvalidOperationException">On invalid configuration.</exception>
    public static IReadOnlyList<IIdentityProvider> Create(
        IConfigurationSection section, IdentityProviderTypeRegistry types, Func<HttpClient> metadataClient, TimeProvider clock, IControls? controls = null)
    {
        var providers = new List<IIdentityProvider>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in section.GetChildren())
        {
            var options = entry.Get<IdentityProviderOptions>() ?? throw new InvalidOperationException($"Identity provider entry '{entry.Path}' is empty.");
            options.Validate();
            if (!ids.Add(options.Id)) throw new InvalidOperationException($"Identity provider id '{options.Id}' is configured more than once.");

            var target = ControlTarget.Provider(options.Id);
            Func<ControlMode> mode = controls is null
                ? () => options.AllowUnscopedTokens ? ControlMode.Off : ControlMode.Enforce
                : () => controls.ModeFor(IdentityControls.TokenScopes, target);
            if (options.RequiredScopes.Count == 0 && mode() != ControlMode.Off)
            {
                throw new InvalidOperationException(
                    $"Identity provider '{options.Id}' must declare RequiredScopes (token-scopes), or set token-scopes off for it in the controls file (overrides.providers.{options.Id}).");
            }

            var provider = types.Resolve(options.Type).Create(options, new IdentityProviderBuildContext(entry, metadataClient, clock));
            providers.Add(new ScopeEnforcingIdentityProvider(provider, options, mode));
        }

        return providers;
    }
}
