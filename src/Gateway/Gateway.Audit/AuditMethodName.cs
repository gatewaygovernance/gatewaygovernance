using System.Collections.Frozen;
using Gateway.Core.Pipeline;

namespace Gateway.Audit;

/// <summary>
/// The JSON-RPC method as audit events, spans and metric tags record it. The audit stage runs before identity, so the
/// method is whatever an unauthenticated caller sent: only a method the gateway registers is kept, and anything else is
/// recorded as <see cref="Unknown"/>. That bounds the event's size and the metric tags' cardinality.
/// </summary>
/// <param name="handlers">The registered method handlers.</param>
public sealed class AuditMethodName(IEnumerable<IMcpMethodHandler> handlers)
{
    /// <summary>Recorded for a method the gateway does not register.</summary>
    public const string Unknown = "unknown";

    /// <summary>Longest method name recorded, even when registered.</summary>
    public const int MaxLength = 64;

    private readonly FrozenSet<string> _known = handlers.Select(h => h.Method).Where(m => m.Length <= MaxLength).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Normalizes a method.
    /// </summary>
    /// <param name="method">The request's method.</param>
    /// <returns>The method when registered, otherwise <see cref="Unknown"/>.</returns>
    public string Of(string? method) => method is not null && _known.Contains(method) ? method : Unknown;
}
