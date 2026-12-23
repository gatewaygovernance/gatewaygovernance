using System.Reflection;
using System.Runtime.Loader;

namespace Platform.Identity.Plugins;

/// <summary>
/// Loads custom <see cref="IIdentityProviderType"/> implementations from plugin assemblies at startup. Each file is read
/// once, checked against the SHA-256 allowlist and its detached signature, and loaded from those same verified bytes
/// (no window to swap the file between check and load). Plugins share the gateway's own assemblies (contracts,
/// IdentityModel) and may bring only managed dependencies that pass the same checks.
/// </summary>
public static class IdentityPluginLoader
{
    /// <summary>
    /// Verifies and loads every plugin assembly in the configured directory.
    /// </summary>
    /// <param name="options">Plugin options.</param>
    /// <returns>Provider types found in the plugins (empty when no directory is configured).</returns>
    /// <exception cref="InvalidOperationException">When any assembly is unlisted, unsigned, wrongly signed, or the configuration is incomplete.</exception>
    public static IReadOnlyList<IIdentityProviderType> Load(IdentityPluginOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Directory)) return [];
        if (!Directory.Exists(options.Directory)) throw new InvalidOperationException($"Identity plugin directory '{options.Directory}' does not exist.");
        if (options.TrustedSigningKeys.Count == 0 || options.AllowedSha256.Count == 0)
        {
            throw new InvalidOperationException("Identity plugins require IdentityPlugins:TrustedSigningKeys and IdentityPlugins:AllowedSha256.");
        }

        var verified = Directory.GetFiles(options.Directory, "*.dll").Order(StringComparer.Ordinal).ToDictionary(path => Path.GetFileNameWithoutExtension(path), path => Verify(path, options));
        var context = new PluginLoadContext(verified);
        return verified.Keys
            .Select(name => context.LoadFromAssemblyName(new AssemblyName(name)))
            .SelectMany(ProviderTypes)
            .ToList();
    }

    /// <summary>
    /// Reads a file and checks its hash and signature, returning the verified bytes.
    /// </summary>
    private static byte[] Verify(string path, IdentityPluginOptions options)
    {
        var name = Path.GetFileName(path);
        var content = File.ReadAllBytes(path);
        var hash = PluginSignature.Sha256(content);
        if (!options.AllowedSha256.Contains(hash, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Identity plugin '{name}' (sha256 {hash}) is not in IdentityPlugins:AllowedSha256.");
        }

        var signaturePath = path + PluginSignature.Extension;
        if (!File.Exists(signaturePath)) throw new InvalidOperationException($"Identity plugin '{name}' is not signed.");
        if (!PluginSignature.Verify(content, File.ReadAllText(signaturePath), options.TrustedSigningKeys))
        {
            throw new InvalidOperationException($"Identity plugin '{name}' has an invalid signature.");
        }

        return content;
    }

    /// <summary>
    /// Instantiates every public, concrete provider type in an assembly.
    /// </summary>
    private static IEnumerable<IIdentityProviderType> ProviderTypes(Assembly assembly) =>
        assembly.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIdentityProviderType).IsAssignableFrom(t))
            .Select(t => (IIdentityProviderType)(Activator.CreateInstance(t)
                ?? throw new InvalidOperationException($"Identity plugin type {t.FullName} could not be created.")));

    /// <summary>
    /// Resolves plugin assemblies from verified bytes. Assemblies the gateway has already loaded (contracts,
    /// IdentityModel) are shared from the default context, so plugin and gateway agree on the contract types; anything
    /// else not shipped with the plugin falls back to the gateway's own dependencies.
    /// </summary>
    /// <param name="verified">Verified assembly bytes by simple name.</param>
    private sealed class PluginLoadContext(IReadOnlyDictionary<string, byte[]> verified) : AssemblyLoadContext("identity-plugins")
    {
        /// <inheritdoc />
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (Default.Assemblies.Any(a => AssemblyName.ReferenceMatchesDefinition(assemblyName, a.GetName()))) return null;
            return verified.TryGetValue(assemblyName.Name!, out var content) ? LoadFromStream(new MemoryStream(content)) : null;
        }
    }
}
