using System.Globalization;

namespace Registry.ConfigApplier;

/// <summary>
/// Writes the <c>mcp-server-isolation</c> chart's egress values for one server from its declaration in
/// <c>config/servers</c> (ADR-0013 decision 5), so the registry record and the network policy share one source.
/// </summary>
internal static class EgressValuesWriter
{
    /// <summary>Command-line flag.</summary>
    public const string Flag = "--emit-egress-values";

    /// <summary>
    /// Writes the values.
    /// </summary>
    /// <param name="servers">Server documents.</param>
    /// <param name="key">Server key.</param>
    /// <param name="output">Where to write.</param>
    /// <exception cref="ArgumentException">When no server has the key.</exception>
    public static void Write(IReadOnlyList<ServerDocument> servers, string key, TextWriter output)
    {
        var server = servers.FirstOrDefault(s => s.Key == key) ?? throw new ArgumentException($"No server '{key}' in config/servers.");
        output.WriteLine($"# Generated from config/servers ({key}) by {Flag}; do not edit.");
        output.WriteLine("egress:");
        output.WriteLine("  enabled: true");
        if (server.Egress.Count == 0)
        {
            output.WriteLine("  allow: []");
            return;
        }

        output.WriteLine("  allow:");
        foreach (var rule in server.Egress.OrderBy(r => r.Host, StringComparer.Ordinal).ThenBy(r => r.Port))
        {
            var cidr = rule.Cidr is null ? string.Empty : $", cidr: \"{rule.Cidr}\"";
            output.WriteLine($"    - {{ host: \"{rule.Host}\", port: {rule.Port.ToString(CultureInfo.InvariantCulture)}{cidr} }}");
        }
    }
}
