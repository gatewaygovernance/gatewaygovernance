using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.TestSupport;

/// <summary>
/// An in-process OIDC issuer: mints RS256 tokens and serves its discovery document and JWKS through
/// <see cref="StubHttpHandler"/>, so the gateway's real validation path (discovery, JWKS, signature) is exercised.
/// </summary>
public sealed class TestIssuer
{
    private RsaSecurityKey _key;

    private readonly IReadOnlyDictionary<string, object> _defaultClaims;

    /// <summary>
    /// Creates an issuer with a fresh RSA key.
    /// </summary>
    /// <param name="issuer">Issuer URL.</param>
    /// <param name="defaultClaims">Claims every minted token carries unless the caller overrides them (e.g. scopes).</param>
    public TestIssuer(string issuer, IReadOnlyDictionary<string, object>? defaultClaims = null)
    {
        Issuer = issuer;
        _defaultClaims = defaultClaims ?? new Dictionary<string, object>();
        _key = NewKey();
    }

    /// <summary>Issuer URL.</summary>
    public string Issuer { get; }

    /// <summary>
    /// Mints a signed token.
    /// </summary>
    /// <param name="subject">The <c>sub</c> claim.</param>
    /// <param name="audience">Audience.</param>
    /// <param name="claims">Extra claims.</param>
    /// <param name="lifetime">Lifetime (negative for an already-expired token).</param>
    /// <param name="signingKey">Override signing key (e.g. a rogue key with this issuer's name).</param>
    /// <returns>The compact JWT.</returns>
    public string Token(
        string subject,
        string audience = TestDefaults.Audience,
        IDictionary<string, object>? claims = null,
        TimeSpan? lifetime = null,
        SecurityKey? signingKey = null)
    {
        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(10));
        var payload = new Dictionary<string, object>(_defaultClaims);
        foreach (var (name, value) in claims ?? new Dictionary<string, object>()) payload[name] = value;
        payload["sub"] = subject;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = payload,
            IssuedAt = expires < now ? expires.AddMinutes(-5) : now,
            NotBefore = expires < now ? expires.AddMinutes(-5) : now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(signingKey ?? _key, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>
    /// Mints an HS256 (symmetric) token with this issuer's name, which the gateway must refuse.
    /// </summary>
    /// <param name="subject">Subject.</param>
    /// <returns>The compact JWT.</returns>
    public string SymmetricToken(string subject) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = TestDefaults.Audience,
        Subject = new ClaimsIdentity([new Claim("sub", subject)]),
        Expires = DateTime.UtcNow.AddMinutes(10),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)), SecurityAlgorithms.HmacSha256),
    });

    /// <summary>
    /// Mints an unsigned token (<c>alg: none</c>) with this issuer's name.
    /// </summary>
    /// <param name="subject">Subject.</param>
    /// <returns>The compact JWT.</returns>
    public string UnsignedToken(string subject) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = TestDefaults.Audience,
        Claims = new Dictionary<string, object> { ["sub"] = subject },
        Expires = DateTime.UtcNow.AddMinutes(10),
    });

    /// <summary>
    /// Mints an algorithm-confusion token: HS256 keyed with this issuer's public RSA key bytes and its key id, which a
    /// validator that trusted the token's <c>alg</c> header would accept.
    /// </summary>
    /// <param name="subject">Subject.</param>
    /// <returns>The compact JWT.</returns>
    public string AlgorithmConfusionToken(string subject) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = TestDefaults.Audience,
        Claims = new Dictionary<string, object> { ["sub"] = subject },
        Expires = DateTime.UtcNow.AddMinutes(10),
        SigningCredentials = new SigningCredentials(
            new SymmetricSecurityKey(_key.Rsa.ExportSubjectPublicKeyInfo()) { KeyId = _key.KeyId }, SecurityAlgorithms.HmacSha256),
    });

    /// <summary>
    /// Rolls the signing key (new key id) and republishes the JWKS, as an IdP does on key rollover.
    /// </summary>
    /// <param name="handler">Stub HTTP handler serving this issuer.</param>
    public void RotateKey(StubHttpHandler handler)
    {
        _key = NewKey();
        Publish(handler);
    }

    /// <summary>
    /// Registers this issuer's discovery document and JWKS with a stub handler.
    /// </summary>
    /// <param name="handler">Stub HTTP handler.</param>
    public void Publish(StubHttpHandler handler)
    {
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });
        handler.Add($"{Issuer}/.well-known/openid-configuration", new JsonObject
        {
            ["issuer"] = Issuer,
            ["jwks_uri"] = $"{Issuer}/jwks",
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
        });
        handler.Add($"{Issuer}/jwks", new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject
            {
                ["kty"] = jwk.Kty,
                ["kid"] = jwk.Kid,
                ["use"] = "sig",
                ["alg"] = "RS256",
                ["n"] = jwk.N,
                ["e"] = jwk.E,
            }),
        });
    }

    /// <summary>
    /// Creates a fresh RSA signing key with a random key id.
    /// </summary>
    private static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };
}
