using System.Reflection;
using McpServer.Sdk.Governance;
using ModelContextProtocol.Server;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace McpServer.Sdk.Manifest;

/// <summary>
/// The connector's registration (<c>config/servers/{key}.yaml</c>, MG-F06), generated from the code: tools with their
/// schemas, data classes, scope, write and idempotency flags and rate limits (MS-F03), prompts and resources with
/// their data classes and scope (MS-F05), and the stack the approved-stack
/// policy judges (approved-server-stack). The pipeline regenerates it and fails when the committed copy differs, so a change to a
/// tool's definition always goes through re-registration and review (MS-08).
/// </summary>
public static class ServerManifest
{
    /// <summary>MCP revision the connector declares (the SDK's default; older revisions still negotiate).</summary>
    public const string ProtocolVersion = "2026-07-28";

    /// <summary>Name of the MCP SDK in the approved-stack policy.</summary>
    public const string McpSdkName = "modelcontextprotocol-csharp";

    private static readonly ISerializer Yaml = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections)
        .Build();

    /// <summary>The MCP SDK version the connector runs on.</summary>
    public static string McpSdkVersion => Version(typeof(McpServerTool).Assembly);

    /// <summary>The SDK and scaffold version (one version: the scaffold is this SDK's template).</summary>
    public static string ScaffoldVersion => Version(typeof(ServerManifest).Assembly);

    /// <summary>
    /// Renders the manifest.
    /// </summary>
    /// <param name="options">Connector options.</param>
    /// <param name="catalog">Governed tools.</param>
    /// <param name="context">Governed prompts and resources.</param>
    /// <returns>The YAML document.</returns>
    public static string Render(ConnectorOptions options, ToolCatalog catalog, ContextCatalog context)
    {
        var document = Present(new Dictionary<string, object?>
        {
            ["key"] = options.Key,
            ["name"] = options.Name,
            ["endpoint"] = options.Endpoint,
            ["version"] = options.Version,
            ["ownerEmail"] = options.OwnerEmail,
            ["runbookUrl"] = options.RunbookUrl,
            ["onCall"] = options.OnCall,
            ["tokenAudience"] = options.Audience,
            ["forwarding"] = options.Forwarding,
            ["stack"] = new Dictionary<string, object>
            {
                ["sdk"] = new Dictionary<string, string> { ["name"] = McpSdkName, ["version"] = McpSdkVersion },
                ["scaffold"] = ScaffoldVersion,
                ["protocolVersion"] = ProtocolVersion,
            },
            ["tools"] = catalog.Tools.OrderBy(t => t.Name, StringComparer.Ordinal).Select(Tool).ToList(),
            ["prompts"] = context.Prompts.OrderBy(p => p.Name, StringComparer.Ordinal).Select(Prompt).ToList() is { Count: > 0 } prompts ? prompts : null,
            ["resources"] = context.Resources.OrderBy(r => r.Name, StringComparer.Ordinal).Select(Resource).ToList() is { Count: > 0 } resources ? resources : null,
        });
        return "# Generated from the connector's code (ADR-0020); regenerate with --write-manifest, never edit by hand.\n" + Yaml.Serialize(document);
    }

    /// <summary>
    /// Describes one tool. Attestation stays with the registry's review, so a new or changed tool registers as pending.
    /// </summary>
    private static Dictionary<string, object> Tool(ToolDescriptor tool) => Present(new()
    {
        ["name"] = tool.Name,
        ["description"] = tool.Description,
        ["inputSchema"] = tool.InputSchema.ToJsonString(),
        ["outputSchema"] = tool.OutputSchema.ToJsonString(),
        ["dataClasses"] = tool.Governance.DataClasses.ToList(),
        ["dataClassesWritten"] = tool.Governance.Writes ? tool.DataClassesWritten.ToList() : null,
        ["requiredScope"] = tool.Governance.RequiredScope,
        ["writes"] = tool.Governance.Writes,
        ["idempotent"] = tool.Governance.Idempotent,
        ["defaultCallsPerMinute"] = tool.Governance.CallsPerMinute,
    });

    /// <summary>
    /// Describes one prompt, in the registry's format (ADR-0010).
    /// </summary>
    private static Dictionary<string, object> Prompt(PromptDescriptor prompt) => Present(new()
    {
        ["name"] = prompt.Name,
        ["description"] = prompt.Description,
        ["arguments"] = prompt.Arguments.Count == 0 ? null : prompt.Arguments.Select(a => Present(new()
        {
            ["name"] = a.Name,
            ["description"] = a.Description,
            ["required"] = a.Required ? true : null,
        })).ToList(),
        ["dataClasses"] = prompt.DataClasses.ToList(),
        ["requiredScope"] = prompt.RequiredScope,
    });

    /// <summary>
    /// Describes one resource or template, in the registry's format (ADR-0010).
    /// </summary>
    private static Dictionary<string, object> Resource(ResourceDescriptor resource) => Present(new()
    {
        ["name"] = resource.Name,
        ["uri"] = resource.Uri,
        ["uriTemplate"] = resource.UriTemplate,
        ["description"] = resource.Description,
        ["mimeType"] = resource.MimeType,
        ["dataClasses"] = resource.DataClasses.ToList(),
        ["requiredScope"] = resource.RequiredScope,
    });

    /// <summary>
    /// Drops absent values, so optional fields are left out rather than written empty.
    /// </summary>
    private static Dictionary<string, object> Present(Dictionary<string, object?> values) =>
        values.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!);

    /// <summary>
    /// Reads an assembly's informational version without build metadata.
    /// </summary>
    private static string Version(Assembly assembly)
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        return version.Split('+')[0];
    }
}
