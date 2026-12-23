using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Platform.Testing;

/// <summary>
/// An in-process OIDC issuer for connector and agent tests: it mints RS256 tokens and serves its discovery document and JWKS to
/// the connector's metadata client (through <see cref="TestIssuers"/>), so the real validation path (discovery, keys,
/// signature, audience) runs.
/// </summary>
public sealed class TestIssuer
{
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };
    private readonly ConcurrentDictionary<string, string> _documents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Creates an issuer and publishes its metadata.
    /// </summary>
    /// <param name="issuer">Issuer URL.</param>
    public TestIssuer(string issuer)
    {
        Issuer = issuer;
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });
        _documents[$"{issuer}/.well-known/openid-configuration"] = new JsonObject
        {
            ["issuer"] = issuer,
            ["jwks_uri"] = $"{issuer}/jwks",
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
        }.ToJsonString();
        _documents[$"{issuer}/jwks"] = new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject { ["kty"] = jwk.Kty, ["kid"] = jwk.Kid, ["use"] = "sig", ["alg"] = "RS256", ["n"] = jwk.N, ["e"] = jwk.E }),
        }.ToJsonString();
    }

    /// <summary>Issuer URL.</summary>
    public string Issuer { get; }

    /// <summary>
    /// Mints a signed token.
    /// </summary>
    /// <param name="subject">The <c>sub</c> claim.</param>
    /// <param name="audience">Audience.</param>
    /// <param name="claims">Extra claims.</param>
    /// <param name="lifetime">Lifetime (negative for an expired token).</param>
    /// <returns>The compact JWT.</returns>
    public string Token(string subject, string audience, IDictionary<string, object>? claims = null, TimeSpan? lifetime = null)
    {
        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(10));
        var payload = new Dictionary<string, object>(claims ?? new Dictionary<string, object>()) { ["sub"] = subject };
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = payload,
            IssuedAt = expires < now ? expires.AddMinutes(-5) : now,
            NotBefore = expires < now ? expires.AddMinutes(-5) : now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>
    /// Returns the metadata document published at a URL, if any.
    /// </summary>
    /// <param name="url">Request URL.</param>
    /// <returns>The document, or <c>null</c>.</returns>
    public string? Document(Uri url) => _documents.GetValueOrDefault(url.GetLeftPart(UriPartial.Path));
}

/// <summary>
/// Serves the metadata of several test issuers to the connector's metadata client.
/// </summary>
/// <param name="issuers">Issuers.</param>
public sealed class TestIssuers(params TestIssuer[] issuers) : HttpMessageHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(issuers.Select(i => i.Document(request.RequestUri!)).FirstOrDefault(d => d is not null) is { } body
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
}
