using LlmGateway.Pipeline.Errors;
using Platform.Policy;

namespace LlmGateway.Pipeline.Routing;

/// <summary>
/// Where a call goes.
/// </summary>
/// <param name="ModelKey">Catalog key.</param>
/// <param name="Version">Catalog version.</param>
/// <param name="Bindings">Bindings of that version, in failover order.</param>
/// <param name="Allowed">The allowlist entry, or <c>null</c> when contract-authorization in audit let an unlisted model through.</param>
public sealed record ModelRoute(string ModelKey, string Version, IReadOnlyList<ProviderBinding> Bindings, AllowedModel? Allowed)
{
    /// <summary>The primary binding (limits and prices are read from it).</summary>
    public ProviderBinding Primary => Bindings[0];
}

/// <summary>
/// Resolves a requested model to an allowlisted version and its bindings (ADR-0017 decision 5). The request names a
/// catalog key, optionally pinned as <c>key@version</c>; raw vendor model ids are never accepted.
/// </summary>
/// <param name="bindings">Provider bindings in force.</param>
public sealed class ModelRouter(BindingCatalogSource bindings)
{
    /// <summary>
    /// Resolves the route.
    /// </summary>
    /// <param name="requested">Requested model.</param>
    /// <param name="allowlist">The principal's allowlist.</param>
    /// <param name="enforce">Whether contract-authorization enforces; in audit an unlisted but bound model is routed and the caller records the finding.</param>
    /// <returns>The route, and whether the model was outside the allowlist.</returns>
    /// <exception cref="LlmRejection">When the model is not allowed (in enforce) or not bound.</exception>
    public (ModelRoute Route, bool Unlisted) Resolve(string requested, ModelAllowlist allowlist, bool enforce)
    {
        var (key, pinned) = Split(requested);
        var allowed = allowlist.Models.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.Ordinal));
        if (allowed is null && enforce) throw NotAllowed(requested);

        var candidates = bindings.Current.For(key);
        if (pinned is not null)
        {
            if (allowed is not null && !allowed.Versions.Contains(pinned, StringComparer.Ordinal))
            {
                if (enforce) throw NotAllowed(requested);
                allowed = null;
            }

            return Route(key, pinned, candidates, allowed);
        }

        var version = allowed is null
            ? candidates.FirstOrDefault()?.Version
            : candidates.Select(b => b.Version).FirstOrDefault(v => allowed.Versions.Contains(v, StringComparer.Ordinal));
        if (version is null) throw Unbound(key);
        return Route(key, version, candidates, allowed);
    }

    /// <summary>
    /// Builds the route for a version, refusing an unbound one. For an allowlisted model only bindings that call the
    /// approved provider model are used (LG-02), so a binding cannot send approved traffic to another model or vendor.
    /// </summary>
    private static (ModelRoute, bool) Route(string key, string version, IReadOnlyList<ProviderBinding> candidates, AllowedModel? allowed)
    {
        var bound = candidates.Where(b => string.Equals(b.Version, version, StringComparison.Ordinal)).ToList();
        if (bound.Count == 0) throw Unbound($"{key}@{version}");
        if (allowed is not null)
        {
            bound = bound.Where(b => string.Equals(b.UpstreamModel, allowed.ModelId, StringComparison.Ordinal)).ToList();
            if (bound.Count == 0) throw Unbound($"{key}@{version} as approved ({allowed.ModelId})");
        }

        return (new ModelRoute(key, version, bound, allowed), allowed is null);
    }

    /// <summary>
    /// Splits <c>key@version</c>.
    /// </summary>
    private static (string Key, string? Version) Split(string requested)
    {
        var at = requested.IndexOf('@', StringComparison.Ordinal);
        return at < 0 ? (requested, null) : (requested[..at], requested[(at + 1)..]);
    }

    /// <summary>
    /// The contract-authorization refusal.
    /// </summary>
    private static LlmRejection NotAllowed(string requested) =>
        LlmRejection.Forbidden(LlmReasons.ModelNotAllowed, $"Model '{requested}' is not in this agent's allowlist.");

    /// <summary>
    /// The refusal for a model no binding serves.
    /// </summary>
    private static LlmRejection Unbound(string model) =>
        new(404, LlmReasons.ModelUnbound, $"No provider binding serves model '{model}'.");
}
