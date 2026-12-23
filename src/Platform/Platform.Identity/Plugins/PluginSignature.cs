using System.Security.Cryptography;

namespace Platform.Identity.Plugins;

/// <summary>
/// Detached signatures for plugin assemblies: base64 of an ECDSA (IEEE P1363) or RSA-PSS signature over the file bytes
/// with SHA-256. Produced by <c>tools/Gateway.PluginSigner</c> in the release pipeline.
/// </summary>
public static class PluginSignature
{
    /// <summary>Extension of the detached signature file next to each assembly.</summary>
    public const string Extension = ".sig";

    /// <summary>
    /// Returns the lowercase hex SHA-256 of content.
    /// </summary>
    /// <param name="content">Bytes.</param>
    /// <returns>Hex digest.</returns>
    public static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>
    /// Signs content with a PEM private key (ECDSA or RSA).
    /// </summary>
    /// <param name="content">Bytes to sign.</param>
    /// <param name="privateKeyPem">PEM private key.</param>
    /// <returns>Base64 signature.</returns>
    public static string Sign(byte[] content, string privateKeyPem)
    {
        if (TryImport(privateKeyPem, ECDsa.Create, out var ecdsa))
        {
            using (ecdsa) return Convert.ToBase64String(ecdsa!.SignData(content, HashAlgorithmName.SHA256));
        }

        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        return Convert.ToBase64String(rsa.SignData(content, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }

    /// <summary>
    /// Verifies a signature against any of the trusted public keys.
    /// </summary>
    /// <param name="content">Signed bytes.</param>
    /// <param name="signatureBase64">Base64 signature.</param>
    /// <param name="trustedKeysPem">Trusted PEM public keys.</param>
    /// <returns><c>true</c> when one trusted key verifies the signature.</returns>
    public static bool Verify(byte[] content, string signatureBase64, IEnumerable<string> trustedKeysPem)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        return trustedKeysPem.Any(pem => VerifyWith(pem, content, signature));
    }

    /// <summary>
    /// Verifies with one key, trying ECDSA then RSA-PSS.
    /// </summary>
    private static bool VerifyWith(string pem, byte[] content, byte[] signature)
    {
        if (TryImport(pem, ECDsa.Create, out var ecdsa))
        {
            using (ecdsa) return ecdsa!.VerifyData(content, signature, HashAlgorithmName.SHA256);
        }

        if (TryImport(pem, RSA.Create, out var rsa))
        {
            using (rsa) return rsa!.VerifyData(content, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }

        throw new InvalidOperationException("A trusted plugin signing key is not a valid ECDSA or RSA PEM key.");
    }

    /// <summary>
    /// Imports a PEM key into a new algorithm instance, or returns <c>false</c> when the key is of another kind.
    /// </summary>
    private static bool TryImport<T>(string pem, Func<T> create, out T? algorithm) where T : AsymmetricAlgorithm
    {
        algorithm = create();
        try
        {
            algorithm.ImportFromPem(pem);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            algorithm.Dispose();
            algorithm = null;
            return false;
        }
    }
}
