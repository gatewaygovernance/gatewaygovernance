using Platform.Identity.Providers.Types;

namespace Platform.Identity.Providers;

/// <summary>
/// Maps configured type names (and aliases) to provider types: the built-ins plus any loaded from verified plugins.
/// A name claimed twice fails startup, so a plugin cannot silently replace a built-in type.
/// </summary>
public sealed class IdentityProviderTypeRegistry
{
    private readonly Dictionary<string, IIdentityProviderType> _types = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Creates the registry.
    /// </summary>
    /// <param name="types">All available types.</param>
    /// <exception cref="InvalidOperationException">When two types claim the same name or alias.</exception>
    public IdentityProviderTypeRegistry(IEnumerable<IIdentityProviderType> types)
    {
        foreach (var type in types)
        {
            foreach (var name in type.Aliases.Prepend(type.Name))
            {
                if (!_types.TryAdd(name, type))
                {
                    throw new InvalidOperationException($"Identity provider type name '{name}' is claimed by both {_types[name].GetType().FullName} and {type.GetType().FullName}.");
                }
            }
        }
    }

    /// <summary>The built-in provider types.</summary>
    public static IReadOnlyList<IIdentityProviderType> BuiltIn { get; } =
    [
        new EntraProviderType(),
        new KeycloakProviderType(),
        new GenericOidcProviderType(),
        new ActiveDirectoryProviderType(),
        new Saml2ProviderType(),
    ];

    /// <summary>
    /// Returns the type registered under a name.
    /// </summary>
    /// <param name="name">Configured type name.</param>
    /// <returns>The type.</returns>
    /// <exception cref="InvalidOperationException">For unknown names.</exception>
    public IIdentityProviderType Resolve(string name) =>
        _types.TryGetValue(name, out var type) ? type : throw new InvalidOperationException($"Identity provider type '{name}' is not supported.");
}
