using System.Net;
using Registry.Domain.Common;

namespace Registry.Domain.Catalog;

/// <summary>
/// Who runs a server and how (MS-O02, ADR-0013 decision 4).
/// </summary>
/// <param name="RunbookUrl">HTTPS link to the server's runbook.</param>
/// <param name="OnCall">On-call rota or contact.</param>
public sealed record ServerOperations(string? RunbookUrl, string? OnCall)
{
    /// <summary>
    /// Validates and trims the fields; an empty declaration is none.
    /// </summary>
    /// <param name="operations">Declared operations.</param>
    /// <returns>The normalized value, or <c>null</c>.</returns>
    /// <exception cref="DomainRuleException">When the runbook is not an absolute HTTPS URL.</exception>
    public static ServerOperations? Normalize(ServerOperations? operations)
    {
        var runbook = Guard.Optional(operations?.RunbookUrl);
        var onCall = Guard.Optional(operations?.OnCall);
        if (runbook is not null && (!Uri.TryCreate(runbook, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new DomainRuleException("catalog.runbook_invalid", "runbookUrl must be an absolute https:// URL.");
        }

        return runbook is null && onCall is null ? null : new ServerOperations(runbook, onCall);
    }
}

/// <summary>
/// A destination the server may reach (MS-11, MS-F11, ADR-0013 decision 5).
/// </summary>
/// <param name="Host">Host name.</param>
/// <param name="Port">TCP port.</param>
/// <param name="Cidr">Address range, when known; host-only rules need an FQDN-aware network policy.</param>
public sealed record EgressRule(string Host, int Port, string? Cidr)
{
    /// <summary>
    /// Validates and normalizes egress rules.
    /// </summary>
    /// <param name="rules">Declared rules.</param>
    /// <returns>Sorted, distinct rules.</returns>
    /// <exception cref="DomainRuleException">When a host, port or CIDR is invalid.</exception>
    public static List<EgressRule> Normalize(IEnumerable<EgressRule>? rules) =>
        (rules ?? []).Select(Validate).Distinct().OrderBy(r => r.Host, StringComparer.Ordinal).ThenBy(r => r.Port).ToList();

    /// <summary>
    /// Validates one rule.
    /// </summary>
    private static EgressRule Validate(EgressRule rule)
    {
        var host = Guard.NotBlank(rule.Host, "egress.host").ToLowerInvariant();
        if (Uri.CheckHostName(host) is UriHostNameType.Unknown or UriHostNameType.Basic)
        {
            throw new DomainRuleException("catalog.egress_host_invalid", $"Egress host '{rule.Host}' is not a host name or address.");
        }

        Guard.InRange(rule.Port, 1, 65535, "egress.port");
        var cidr = Guard.Optional(rule.Cidr);
        if (cidr is not null && !IPNetwork.TryParse(cidr, out _))
        {
            throw new DomainRuleException("catalog.egress_cidr_invalid", $"Egress CIDR '{cidr}' for {host} is not a valid network.");
        }

        return new EgressRule(host, rule.Port, cidr);
    }
}

/// <summary>
/// Per-server limits the gateway applies (MS-F09, ADR-0013 decision 6). Each can only tighten the gateway's own ceiling.
/// </summary>
/// <param name="TimeoutSeconds">Longest call (1-300 seconds).</param>
/// <param name="MaxResponseBytes">Largest reply (1 KiB-100 MiB).</param>
/// <param name="MaxItems">Most entries in a reply's result list (1-10000).</param>
public sealed record ServerBounds(int? TimeoutSeconds, int? MaxResponseBytes, int? MaxItems)
{
    /// <summary>
    /// Validates bounds; an empty declaration is none.
    /// </summary>
    /// <param name="bounds">Declared bounds.</param>
    /// <returns>The bounds, or <c>null</c>.</returns>
    /// <exception cref="DomainRuleException">When a value is out of range.</exception>
    public static ServerBounds? Normalize(ServerBounds? bounds)
    {
        if (bounds is null || bounds == new ServerBounds(null, null, null)) return null;
        if (bounds.TimeoutSeconds is { } timeout) Guard.InRange(timeout, 1, 300, "bounds.timeoutSeconds");
        if (bounds.MaxResponseBytes is { } bytes) Guard.InRange(bytes, 1024, 100 * 1024 * 1024, "bounds.maxResponseBytes");
        if (bounds.MaxItems is { } items) Guard.InRange(items, 1, 10_000, "bounds.maxItems");
        return bounds;
    }
}
