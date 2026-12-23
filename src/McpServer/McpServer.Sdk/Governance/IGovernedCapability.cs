namespace McpServer.Sdk.Governance;

/// <summary>
/// A governed capability (a tool, a prompt or a resource) as the access contract names and pins it: one authorization
/// path, one audit record and one span shape serve all three (ADR-0010, ADR-0020).
/// </summary>
public interface IGovernedCapability
{
    /// <summary>Capability kind (<c>tool</c>, <c>prompt</c> or <c>resource</c>, as in the access contract).</summary>
    string Kind { get; }

    /// <summary>Name on this server.</summary>
    string Name { get; }

    /// <summary>The MCP method that uses it (<c>tools/call</c>, <c>prompts/get</c> or <c>resources/read</c>).</summary>
    string Method { get; }

    /// <summary>Data classes it returns or acts on.</summary>
    IReadOnlyList<string> DataClasses { get; }

    /// <summary>Scope the caller's token must carry.</summary>
    string RequiredScope { get; }

    /// <summary>Its own limit per agent.</summary>
    int CallsPerMinute { get; }

    /// <summary>The manifest hash the catalog must pin (MS-08).</summary>
    string ManifestHash { get; }
}
