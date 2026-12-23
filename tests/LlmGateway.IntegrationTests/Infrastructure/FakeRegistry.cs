using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Gateway.TestSupport;
using LlmGateway.Pipeline.Credentials;
using Platform.Policy;
using Platform.Policy.Client;

namespace LlmGateway.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for the registry's gateway API: effective policies (through <see cref="FakePolicyProvider"/>), model
/// allowlists and virtual key introspection (over HTTP, so the gateway's real registry clients run).
/// </summary>
public sealed class FakeRegistry
{
    /// <summary>Registry base URL.</summary>
    public const string BaseUrl = "https://registry.test";

    private readonly ConcurrentDictionary<string, CredentialIntrospection> _keys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ModelAllowlist> _allowlists = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the registry and wires its endpoints.
    /// </summary>
    public FakeRegistry()
    {
        Handler.Handle($"{BaseUrl}/v1/gateway/credentials/introspection", async request =>
        {
            var body = await request.Content!.ReadFromJsonAsync<CredentialIntrospectionRequest>(RegistryPolicyClient.Json);
            IntrospectionCalls++;
            return Json(_keys.GetValueOrDefault(VirtualKey.Hash(body!.Key)) ?? CredentialIntrospection.Inactive);
        });
    }

    /// <summary>HTTP handler serving the registry.</summary>
    public StubHttpHandler Handler { get; } = new();

    /// <summary>Effective policies.</summary>
    public FakePolicyProvider Policies { get; } = new();

    /// <summary>Introspection requests served.</summary>
    public int IntrospectionCalls { get; private set; }

    /// <summary>
    /// Registers an agent: its policy, its allowlist, and optionally an active virtual key.
    /// </summary>
    /// <param name="policy">Effective policy.</param>
    /// <param name="models">Allowed models.</param>
    /// <param name="key">Virtual key bound to the agent's principal, if any.</param>
    public void Register(EffectivePolicyDto policy, IReadOnlyList<AllowedModel> models, string? key = null)
    {
        Policies.Set(policy);
        SetAllowlist(policy.PrincipalId, models);
        if (key is not null)
        {
            _keys[VirtualKey.Hash(key)] = new CredentialIntrospection(true, policy.AgentId, policy.ExternalKey, policy.PrincipalId, policy.Environment, DateTimeOffset.UtcNow.AddDays(30));
        }
    }

    /// <summary>
    /// Sets a principal's allowlist.
    /// </summary>
    /// <param name="principal">Principal.</param>
    /// <param name="models">Allowed models.</param>
    public void SetAllowlist(string principal, IReadOnlyList<AllowedModel> models)
    {
        _allowlists[principal] = new ModelAllowlist(principal, models);
        Handler.Handle($"{BaseUrl}/v1/gateway/models/allowlist/{Uri.EscapeDataString(principal)}", _ => Task.FromResult(Json(_allowlists[principal])));
    }

    /// <summary>
    /// Revokes a key.
    /// </summary>
    /// <param name="key">Key.</param>
    public void Revoke(string key) => _keys.TryRemove(VirtualKey.Hash(key), out _);

    /// <summary>
    /// A JSON response in the registry's wire format.
    /// </summary>
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: RegistryPolicyClient.Json) };
}
