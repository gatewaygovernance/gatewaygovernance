using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace Gateway.TestSupport;

/// <summary>
/// An in-process SAML 2.0 IdP: signs assertions with a self-signed certificate and serves metadata listing it (plus an
/// encryption-only certificate that must never be accepted for signatures).
/// </summary>
public sealed class TestSamlIssuer
{
    private readonly X509Certificate2 _signing = CreateCertificate("CN=test-saml-signing");
    private readonly X509Certificate2 _encryption = CreateCertificate("CN=test-saml-encryption");
    private readonly Saml2SecurityTokenHandler _handler = new();

    /// <summary>
    /// Creates the issuer.
    /// </summary>
    /// <param name="entityId">IdP entity id (assertion issuer).</param>
    /// <param name="metadataUrl">Where the metadata is served.</param>
    public TestSamlIssuer(string entityId, string metadataUrl)
    {
        EntityId = entityId;
        MetadataUrl = metadataUrl;
    }

    /// <summary>IdP entity id.</summary>
    public string EntityId { get; }

    /// <summary>Metadata URL.</summary>
    public string MetadataUrl { get; }

    /// <summary>
    /// Mints a signed assertion, base64-encoded as presented in a header.
    /// </summary>
    /// <param name="subject">NameID.</param>
    /// <param name="audience">Audience restriction.</param>
    /// <param name="attributes">Attributes (e.g. persona).</param>
    /// <param name="lifetime">Lifetime (negative for an expired assertion).</param>
    /// <param name="oneTimeUse">Adds a <c>OneTimeUse</c> condition.</param>
    /// <param name="signWithEncryptionKey">Signs with the encryption-only certificate (must be rejected).</param>
    /// <returns>The base64 assertion.</returns>
    public string Assertion(
        string subject,
        string audience = TestDefaults.Audience,
        IDictionary<string, string>? attributes = null,
        TimeSpan? lifetime = null,
        bool oneTimeUse = false,
        bool signWithEncryptionKey = false)
    {
        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(10));
        // SAML requires at least one attribute in an AttributeStatement, so every assertion carries a display name.
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, subject), new("displayName", subject) };
        claims.AddRange((attributes ?? new Dictionary<string, string>()).Select(a => new Claim(a.Key, a.Value)));
        var token = (Saml2SecurityToken)_handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = EntityId,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = expires < now ? expires.AddMinutes(-5) : now,
            NotBefore = expires < now ? expires.AddMinutes(-5) : now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new X509SecurityKey(signWithEncryptionKey ? _encryption : _signing), SecurityAlgorithms.RsaSha256Signature, SecurityAlgorithms.Sha256Digest),
        });
        if (oneTimeUse) token.Assertion.Conditions.OneTimeUse = true;
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(_handler.WriteToken(token)));
    }

    /// <summary>
    /// Serves this IdP's metadata.
    /// </summary>
    /// <param name="handler">Stub HTTP handler.</param>
    public void Publish(StubHttpHandler handler) => handler.AddText(MetadataUrl, Metadata(), "application/samlmetadata+xml");

    /// <summary>
    /// Builds SAML metadata with a signing and an encryption key descriptor.
    /// </summary>
    private string Metadata() =>
        $"""
         <md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="{EntityId}">
           <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
             <md:KeyDescriptor use="signing"><ds:KeyInfo><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(_signing.RawData)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo></md:KeyDescriptor>
             <md:KeyDescriptor use="encryption"><ds:KeyInfo><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(_encryption.RawData)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo></md:KeyDescriptor>
           </md:IDPSSODescriptor>
         </md:EntityDescriptor>
         """;

    /// <summary>
    /// Creates a self-signed RSA certificate with its private key.
    /// </summary>
    private static X509Certificate2 CreateCertificate(string subject)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
