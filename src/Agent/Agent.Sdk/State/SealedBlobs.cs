using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.State;

/// <summary>
/// Typed, encrypted state (AR-05): AES-256-GCM with the key from the secret store, and the storage key as associated
/// data, so a blob decrypts only under the key it was written to. A blob that fails authentication is refused.
/// </summary>
public sealed class SealedBlobs
{
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    /// <summary>HKDF context separating the storage-key HMAC key from the encryption key.</summary>
    private static readonly byte[] KeyingInfo = "agent-state-keys"u8.ToArray();

    private readonly IStateBlobs _blobs;
    private readonly byte[] _key;
    private readonly byte[] _keyingKey;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="blobs">Blob storage.</param>
    /// <param name="options">Agent options (the key).</param>
    /// <param name="environment">Host environment: a generated key is used only in Development.</param>
    /// <exception cref="InvalidOperationException">When no key is configured outside Development.</exception>
    public SealedBlobs(IStateBlobs blobs, IOptions<AgentOptions> options, IHostEnvironment environment)
    {
        _blobs = blobs;
        _key = options.Value.Conversation.Key()
               ?? (environment.IsDevelopment() ? RandomNumberGenerator.GetBytes(32) : throw new InvalidOperationException("Agent:Conversation:EncryptionKey is required."));
        _keyingKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, _key, 32, info: KeyingInfo);
    }

    /// <summary>The underlying storage, for index operations.</summary>
    public IStateBlobs Blobs => _blobs;

    /// <summary>
    /// Reads and decrypts a value.
    /// </summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="key">Storage key.</param>
    /// <returns>The value, or <c>null</c>.</returns>
    /// <exception cref="CryptographicException">When the blob was altered or written under another key.</exception>
    public async Task<T?> GetAsync<T>(string key)
        where T : class
    {
        if (await _blobs.GetAsync(key) is not { } blob) return null;
        var plain = new byte[blob.Length - NonceBytes - TagBytes];
        using var aes = new AesGcm(_key, TagBytes);
        aes.Decrypt(blob.AsSpan(0, NonceBytes), blob.AsSpan(NonceBytes + TagBytes), blob.AsSpan(NonceBytes, TagBytes), plain, Encoding.UTF8.GetBytes(key));
        return JsonSerializer.Deserialize<T>(plain);
    }

    /// <summary>
    /// Encrypts and writes a value.
    /// </summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="key">Storage key.</param>
    /// <param name="value">Value.</param>
    /// <param name="index">Index the key belongs to.</param>
    /// <param name="ttl">Lifetime.</param>
    /// <returns>A task completing when stored.</returns>
    public Task SetAsync<T>(string key, T value, string index, TimeSpan ttl)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(value);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var tag = new byte[TagBytes];
        var cipher = new byte[plain.Length];
        using var aes = new AesGcm(_key, TagBytes);
        aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(key));
        return _blobs.SetAsync(key, [.. nonce, .. tag, .. cipher], index, ttl);
    }

    /// <summary>
    /// Pseudonymizes an identifier for use in a key, so storage keys never hold a person's identifier. The HMAC key is
    /// derived from the secret-store key, so a key cannot be matched to a person by hashing guessed identifiers.
    /// </summary>
    /// <param name="value">Identifier.</param>
    /// <returns>Hex HMAC-SHA-256.</returns>
    public string Pseudonym(string value) => Convert.ToHexString(HMACSHA256.HashData(_keyingKey, Encoding.UTF8.GetBytes(value)));
}
