using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Linq;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Tokens;

namespace Platform.Identity.Providers.Saml;

/// <summary>
/// The parts of SAML 2.0 / ADFS federation metadata the gateway trusts: the IdP entity id and its signing keys.
/// </summary>
/// <param name="EntityId">IdP entity id (the assertion <c>Issuer</c>).</param>
/// <param name="SigningKeys">Signing certificates' keys.</param>
public sealed record SamlIdpMetadata(string EntityId, IReadOnlyList<SecurityKey> SigningKeys);

/// <summary>
/// Parses SAML metadata (<c>EntityDescriptor</c>) with a hardened XML reader. Signing keys are taken from every
/// <c>KeyDescriptor</c> marked <c>use="signing"</c> or unmarked, in IdP and security-token-service role descriptors.
/// </summary>
public sealed class SamlMetadataRetriever : IConfigurationRetriever<SamlIdpMetadata>
{
    /// <summary>Largest metadata document accepted (ADFS metadata with many endpoints is a few hundred KB).</summary>
    private const int MaxMetadataCharacters = 2 * 1024 * 1024;

    private static readonly XNamespace Md = "urn:oasis:names:tc:SAML:2.0:metadata";
    private static readonly XNamespace Ds = "http://www.w3.org/2000/09/xmldsig#";

    /// <inheritdoc />
    public async Task<SamlIdpMetadata> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel) =>
        Parse(await retriever.GetDocumentAsync(address, cancel));

    /// <summary>
    /// Parses a metadata document.
    /// </summary>
    /// <param name="xml">Metadata XML.</param>
    /// <returns>Entity id and signing keys.</returns>
    /// <exception cref="InvalidOperationException">When the document has no entity id or no signing certificate.</exception>
    public static SamlIdpMetadata Parse(string xml)
    {
        var settings = UnvalidatedToken.SafeReaderSettings();
        settings.MaxCharactersInDocument = MaxMetadataCharacters;
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        var root = XDocument.Load(reader).Root;
        if (root is null || root.Name != Md + "EntityDescriptor") throw new InvalidOperationException("SAML metadata has no EntityDescriptor.");

        var entityId = (string?)root.Attribute("entityID") ?? throw new InvalidOperationException("SAML metadata has no entityID.");
        var keys = root.Descendants(Md + "KeyDescriptor")
            .Where(k => (string?)k.Attribute("use") is null or "signing")
            .SelectMany(k => k.Descendants(Ds + "X509Certificate"))
            .Select(c => c.Value.Trim())
            .Distinct(StringComparer.Ordinal)
            .Select(SecurityKey (raw) => new X509SecurityKey(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(raw))))
            .ToList();

        return keys.Count == 0
            ? throw new InvalidOperationException("SAML metadata has no signing certificate.")
            : new SamlIdpMetadata(entityId, keys);
    }
}
