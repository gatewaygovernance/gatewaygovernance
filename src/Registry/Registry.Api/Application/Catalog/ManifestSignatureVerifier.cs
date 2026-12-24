using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Registry.Domain.Catalog;
using Registry.Infrastructure.Catalog;

namespace Registry.Api.Application.Catalog;

/// <summary>
/// Verifies a server's manifest signature (manifest-signature, ADR-0013 decision 3): a compact JWS (ES256 or RS256) signed by a
/// trusted key whose payload names the server (<c>server</c>) and the manifest digest (<c>digest</c>) of exactly what
/// was registered. Trusted keys are PEM public keys in configuration, so any CI system can sign. A key file that is
/// configured but unreadable fails startup.
/// </summary>
public sealed class ManifestSignatureVerifier
{
    private static readonly string[] Algorithms = [SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.RsaSha256];

    private readonly JsonWebTokenHandler _handler = new();
    private readonly IReadOnlyList<SecurityKey> _keys;

    /// <summary>
    /// Loads the trusted keys.
    /// </summary>
    /// <param name="options">Catalog settings.</param>
    /// <exception cref="InvalidOperationException">When a key file is missing or holds no public key.</exception>
    public ManifestSignatureVerifier(IOptions<CatalogOptions> options) =>
        _keys = [.. options.Value.Attestation.TrustedKeys.Select(k => Load(k.Key, k.Value))];

    /// <summary>
    /// Returns the trusted key id that signed the server's current manifest, or <c>null</c> when the server is unsigned
    /// or the signature does not verify.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <returns>Key id, or <c>null</c>.</returns>
    public async Task<string?> VerifyAsync(McpServer server)
    {
        if (server.ManifestSignature is not { } signature || _keys.Count == 0) return null;

        var result = await _handler.ValidateTokenAsync(signature, new TokenValidationParameters
        {
            IssuerSigningKeys = _keys,
            ValidAlgorithms = Algorithms,
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false,
            RequireExpirationTime = false,
            RequireSignedTokens = true,
            TryAllIssuerSigningKeys = false,
        });
        if (!result.IsValid || result.SecurityToken is not JsonWebToken token) return null;

        var matches = token.TryGetPayloadValue<string>("server", out var key) && key == server.Key
                      && token.TryGetPayloadValue<string>("digest", out var digest) && digest == ServerManifest.Digest(server);
        return matches ? token.Kid : null;
    }

    /// <summary>
    /// Loads one trusted public key from PEM.
    /// </summary>
    private static SecurityKey Load(string keyId, string path)
    {
        var pem = File.Exists(path) ? File.ReadAllText(path) : throw new InvalidOperationException($"Trusted manifest key '{keyId}': '{path}' does not exist.");
        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(pem);
            return new ECDsaSecurityKey(ecdsa) { KeyId = keyId };
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            ecdsa.Dispose();
        }

        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
            return new RsaSecurityKey(rsa) { KeyId = keyId };
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            rsa.Dispose();
            throw new InvalidOperationException($"Trusted manifest key '{keyId}' in '{path}' is not an EC or RSA PEM public key.", ex);
        }
    }
}
