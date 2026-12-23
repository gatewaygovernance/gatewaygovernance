using System.Security.Cryptography;
using Gateway.TestSupport;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Platform.Identity.Plugins;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Plugin loading (3.6, 3.12): only assemblies that are both allowlisted by SHA-256 and signed by a trusted key load;
/// anything else stops startup. A loaded plugin type builds a working provider from configuration.
/// </summary>
public sealed class PluginLoaderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("gw-plugins-").FullName;
    private readonly ECDsa _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _pluginPath;

    /// <summary>
    /// Copies the sample plugin into a fresh plugin directory.
    /// </summary>
    public PluginLoaderTests()
    {
        _pluginPath = Path.Combine(_directory, "Gateway.SamplePlugin.dll");
        File.Copy(SamplePluginBuildOutput(), _pluginPath);
    }

    /// <summary>A signed, allowlisted plugin loads and its provider validates tokens.</summary>
    [Fact]
    public async Task SignedAllowlistedPlugin_LoadsAndValidates()
    {
        Sign(_signingKey);
        var type = Assert.Single(IdentityPluginLoader.Load(Options()));
        using var partnerKey = RSA.Create(2048);
        var harness = new ProviderHarness();
        var registry = harness.Build(
            ProviderHarness.One("static-key", "Subject", new Dictionary<string, string?>
            {
                ["Issuer"] = "https://static.partner.test",
                ["publicKeyPem"] = partnerKey.ExportSubjectPublicKeyInfoPem(),
            }),
            type);

        var identity = await ProviderHarness.Subject(registry, PartnerToken(partnerKey));

        Assert.Equal("static-key", type.Name);
        Assert.Equal(("partner-user", "pharmacy_user"), (identity.Subject, identity.Persona));
        Assert.NotEqual(typeof(PluginLoaderTests).Assembly, type.GetType().Assembly);
    }

    /// <summary>Unlisted, unsigned, wrongly signed and tampered plugins all stop startup.</summary>
    /// <param name="kind">Case.</param>
    [Theory]
    [InlineData("unlisted")]
    [InlineData("unsigned")]
    [InlineData("untrusted-key")]
    [InlineData("tampered")]
    public void UntrustedPlugin_FailsStartup(string kind)
    {
        var options = Options();
        switch (kind)
        {
            case "unlisted":
                Sign(_signingKey);
                options.AllowedSha256 = [new string('0', 64)];
                break;
            case "unsigned":
                break;
            case "untrusted-key":
                using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256)) Sign(other);
                break;
            default:
                Sign(_signingKey);
                var bytes = File.ReadAllBytes(_pluginPath);
                bytes[^1] ^= 0xFF;
                File.WriteAllBytes(_pluginPath, bytes);
                options.AllowedSha256 = [PluginSignature.Sha256(bytes)];
                break;
        }

        Assert.Throws<InvalidOperationException>(() => IdentityPluginLoader.Load(options));
    }

    /// <summary>A configured but missing directory, or missing trust settings, stop startup; no directory means no plugins.</summary>
    [Fact]
    public void Configuration_IsValidated()
    {
        Assert.Empty(IdentityPluginLoader.Load(new IdentityPluginOptions()));
        Assert.Throws<InvalidOperationException>(() => IdentityPluginLoader.Load(new IdentityPluginOptions { Directory = Path.Combine(_directory, "missing") }));
        Assert.Throws<InvalidOperationException>(() => IdentityPluginLoader.Load(new IdentityPluginOptions { Directory = _directory }));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _signingKey.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (UnauthorizedAccessException)
        {
            // Loaded assemblies are read from bytes, so this only happens if a test failed mid-copy.
        }
    }

    /// <summary>
    /// Options trusting <see cref="_signingKey"/> and the current plugin bytes.
    /// </summary>
    private IdentityPluginOptions Options() => new()
    {
        Directory = _directory,
        TrustedSigningKeys = [_signingKey.ExportSubjectPublicKeyInfoPem()],
        AllowedSha256 = [PluginSignature.Sha256(File.ReadAllBytes(_pluginPath))],
    };

    /// <summary>
    /// Writes the plugin's detached signature with a key.
    /// </summary>
    private void Sign(ECDsa key) =>
        File.WriteAllText(_pluginPath + PluginSignature.Extension, PluginSignature.Sign(File.ReadAllBytes(_pluginPath), key.ExportPkcs8PrivateKeyPem()));

    /// <summary>
    /// A token from the static-key partner.
    /// </summary>
    private static string PartnerToken(RSA key) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = "https://static.partner.test",
        Audience = TestDefaults.Audience,
        Claims = new Dictionary<string, object> { ["sub"] = "partner-user", ["persona"] = "pharmacy_user" },
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(new RsaSecurityKey(key), SecurityAlgorithms.RsaSha256),
    });

    /// <summary>
    /// Locates the sample plugin's build output (same configuration and framework as this test assembly).
    /// </summary>
    private static string SamplePluginBuildOutput()
    {
        var output = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var path = Path.Combine(output.Parent!.Parent!.Parent!.Parent!.FullName, "Gateway.SamplePlugin", "bin", output.Parent.Name, output.Name, "Gateway.SamplePlugin.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException("Build the sample plugin first.", path);
    }
}
