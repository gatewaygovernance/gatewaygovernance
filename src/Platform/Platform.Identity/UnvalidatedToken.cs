using System.Text;
using System.Xml;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Platform.Identity;

/// <summary>
/// Token encodings the gateway can route to a provider.
/// </summary>
public enum TokenFormat
{
    /// <summary>A signed JWT (JWS compact serialization).</summary>
    Jwt,

    /// <summary>A SAML 2.0 assertion (raw XML or base64-encoded XML).</summary>
    Saml2,
}

/// <summary>
/// The format and claimed issuer of a token, read without any validation. Used only to choose which provider validates
/// the token; nothing read here is trusted.
/// </summary>
/// <param name="Format">Token format.</param>
/// <param name="Issuer">Claimed issuer.</param>
public sealed record UnvalidatedToken(TokenFormat Format, string Issuer)
{
    /// <summary>Largest token accepted for parsing (SAML assertions with certificates are a few KB).</summary>
    public const int MaxTokenLength = 64 * 1024;

    private const string Saml2AssertionNamespace = "urn:oasis:names:tc:SAML:2.0:assertion";

    /// <summary>
    /// Detects the format and reads the claimed issuer.
    /// </summary>
    /// <param name="token">Raw token as presented.</param>
    /// <returns>The unvalidated token header data.</returns>
    /// <exception cref="IdentityRejection">When the token is oversized, malformed, encrypted or of an unknown format.</exception>
    public static UnvalidatedToken Read(string token)
    {
        if (token.Length > MaxTokenLength) throw Malformed();
        if (token.Count(c => c == '.') == 2) return new UnvalidatedToken(TokenFormat.Jwt, ReadJwtIssuer(token));

        var xml = token.TrimStart().StartsWith('<') ? token : DecodeBase64(token);
        return new UnvalidatedToken(TokenFormat.Saml2, ReadSamlIssuer(xml));
    }

    /// <summary>
    /// Returns the XML of a SAML token presented either raw or base64-encoded.
    /// </summary>
    /// <param name="token">Raw token as presented.</param>
    /// <returns>The assertion XML.</returns>
    public static string SamlXml(string token) => token.TrimStart().StartsWith('<') ? token : DecodeBase64(token);

    /// <summary>
    /// Reads <c>iss</c> from a JWS without validating it.
    /// </summary>
    private static string ReadJwtIssuer(string token)
    {
        try
        {
            var issuer = new JsonWebToken(token).Issuer;
            return string.IsNullOrEmpty(issuer) ? throw Malformed() : issuer;
        }
        catch (ArgumentException)
        {
            throw Malformed();
        }
    }

    /// <summary>
    /// Reads the <c>Issuer</c> of a SAML 2.0 assertion with a hardened reader (no DTDs, no external resolution).
    /// </summary>
    private static string ReadSamlIssuer(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), SafeReaderSettings());
            reader.MoveToContent();
            if (reader.LocalName != "Assertion" || reader.NamespaceURI != Saml2AssertionNamespace) throw Malformed();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Issuer" && reader.NamespaceURI == Saml2AssertionNamespace)
                {
                    var issuer = reader.ReadElementContentAsString().Trim();
                    return issuer.Length == 0 ? throw Malformed() : issuer;
                }
            }

            throw Malformed();
        }
        catch (XmlException)
        {
            throw Malformed();
        }
    }

    /// <summary>
    /// Settings for parsing untrusted XML: DTD processing prohibited, no resolver, bounded size.
    /// </summary>
    /// <returns>Reader settings.</returns>
    public static XmlReaderSettings SafeReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxTokenLength,
        IgnoreComments = true,
    };

    /// <summary>
    /// Decodes standard or URL-safe base64.
    /// </summary>
    private static string DecodeBase64(string value)
    {
        var normalized = value.Trim().Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + ((4 - (normalized.Length % 4)) % 4), '=');
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
        }
        catch (FormatException)
        {
            throw Malformed();
        }
    }

    /// <summary>
    /// The structured rejection for an unreadable token.
    /// </summary>
    private static IdentityRejection Malformed() => IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The token is malformed.");
}
