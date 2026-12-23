using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gateway.Routing.Mrtr;

/// <summary>
/// Who and what a multi round-trip state belongs to. A retry is accepted only from the same agent identity, for the
/// same subject, environment, server and capability.
/// </summary>
/// <param name="ServerKey">Backend server.</param>
/// <param name="Capability">Capability as <c>{kind}:{server-side name}</c>.</param>
/// <param name="ActorIssuer">Agent token issuer.</param>
/// <param name="ActorSubject">Agent principal.</param>
/// <param name="SubjectIssuer">Subject token issuer.</param>
/// <param name="SubjectId">Subject principal.</param>
/// <param name="Environment">Gateway environment.</param>
public sealed record StateBinding(string ServerKey, string Capability, string ActorIssuer, string ActorSubject, string? SubjectIssuer, string? SubjectId, string Environment);

/// <summary>
/// The content of a sealed state.
/// </summary>
/// <param name="BackendState">The backend's own <c>requestState</c>, returned to it verbatim on the retry.</param>
/// <param name="InputKeys">Keys of the input requests the agent was asked; only their responses are forwarded.</param>
public sealed record OpenedState(string? BackendState, IReadOnlyList<string> InputKeys);

/// <summary>
/// Seals the <c>requestState</c> of interim results the gateway relays (AES-256-GCM). The agent only ever sees the
/// gateway's sealed state, which wraps the backend's state together with its binding and expiry. A retry with state
/// that is tampered with, expired, or presented by another agent, subject or for another tool is refused before
/// anything reaches the backend. This protects backends that do not protect their own state, as the specification
/// requires them to.
/// </summary>
public sealed class RequestStateProtector
{
    private const string Prefix = "gw1.";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] AssociatedData = Encoding.ASCII.GetBytes("mcp-gateway/request-state/v1");

    private readonly byte[] _key;
    private readonly TimeProvider _clock;
    private readonly MrtrOptions _options;

    /// <summary>
    /// Creates the protector.
    /// </summary>
    /// <param name="options">Multi round-trip options (key, lifetime).</param>
    /// <param name="clock">Time source.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="InvalidOperationException">When a configured key is not 256 bits.</exception>
    public RequestStateProtector(IOptions<MrtrOptions> options, TimeProvider clock, ILogger<RequestStateProtector> logger)
    {
        _options = options.Value;
        _clock = clock;
        if (string.IsNullOrWhiteSpace(_options.StateKey))
        {
            logger.LogWarning("Gateway:Mrtr:StateKey is not set; multi round-trip retries only succeed on the replica that issued them.");
            _key = RandomNumberGenerator.GetBytes(32);
            return;
        }

        _key = Convert.FromBase64String(_options.StateKey.Trim());
        if (_key.Length != 32) throw new InvalidOperationException("Gateway:Mrtr:StateKey must be a base64 256-bit key.");
    }

    /// <summary>
    /// Seals a state for the agent.
    /// </summary>
    /// <param name="binding">Who and what the state belongs to.</param>
    /// <param name="backendState">The backend's state, if it sent one.</param>
    /// <param name="inputKeys">Keys of the input requests relayed.</param>
    /// <returns>The opaque state for the agent.</returns>
    public string Seal(StateBinding binding, string? backendState, IReadOnlyList<string> inputKeys)
    {
        var payload = new Payload(binding, backendState, inputKeys, _clock.GetUtcNow().Add(_options.StateLifetime).ToUnixTimeSeconds());
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload);
        var sealedBytes = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = sealedBytes.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintext, sealedBytes.AsSpan(NonceSize, plaintext.Length), sealedBytes.AsSpan(NonceSize + plaintext.Length), AssociatedData);
        return Prefix + Base64Url(sealedBytes);
    }

    /// <summary>
    /// Opens a state presented on a retry.
    /// </summary>
    /// <param name="token">State from the agent.</param>
    /// <param name="expected">Binding of the retry request.</param>
    /// <param name="state">The opened state.</param>
    /// <returns><c>false</c> when the state is malformed, tampered with, expired or bound to something else.</returns>
    public bool TryOpen(string token, StateBinding expected, out OpenedState? state)
    {
        state = null;
        if (!token.StartsWith(Prefix, StringComparison.Ordinal)) return false;

        try
        {
            var sealedBytes = FromBase64Url(token[Prefix.Length..]);
            if (sealedBytes.Length < NonceSize + TagSize) return false;
            var length = sealedBytes.Length - NonceSize - TagSize;
            var plaintext = new byte[length];
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(sealedBytes.AsSpan(0, NonceSize), sealedBytes.AsSpan(NonceSize, length), sealedBytes.AsSpan(NonceSize + length), plaintext, AssociatedData);

            var payload = JsonSerializer.Deserialize<Payload>(plaintext);
            if (payload is null || payload.Binding != expected || _clock.GetUtcNow().ToUnixTimeSeconds() > payload.ExpiresAt) return false;

            state = new OpenedState(payload.BackendState, payload.InputKeys);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Base64url without padding.
    /// </summary>
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Decodes base64url without padding.
    /// </summary>
    private static byte[] FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
    }

    /// <summary>
    /// Sealed content.
    /// </summary>
    /// <param name="Binding">Binding.</param>
    /// <param name="BackendState">Backend state.</param>
    /// <param name="InputKeys">Relayed input request keys.</param>
    /// <param name="ExpiresAt">Expiry (Unix seconds).</param>
    private sealed record Payload(
        [property: JsonPropertyName("b")] StateBinding Binding,
        [property: JsonPropertyName("s")] string? BackendState,
        [property: JsonPropertyName("k")] IReadOnlyList<string> InputKeys,
        [property: JsonPropertyName("e")] long ExpiresAt);
}
