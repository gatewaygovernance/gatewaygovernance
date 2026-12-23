using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using McpServer.Sdk.Hosting;
using McpServer.Sdk.Projection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Platform.Policy;
using Platform.Security.Manifests;

namespace McpServer.Sdk.Governance;

/// <summary>
/// One governed tool: its MCP definition, its governance, the manifest hash the catalog must pin, and its projection
/// and de-identification rules.
/// </summary>
/// <param name="Name">Tool name.</param>
/// <param name="Description">Description.</param>
/// <param name="InputSchema">Input schema.</param>
/// <param name="OutputSchema">Output schema.</param>
/// <param name="Governance">Governance.</param>
/// <param name="ManifestHash">Hash of name, description and schemas (MS-08).</param>
/// <param name="Shape">Projection rules of the result type.</param>
public sealed record ToolDescriptor(
    string Name,
    string Description,
    JsonNode InputSchema,
    JsonNode OutputSchema,
    ToolGovernanceAttribute Governance,
    string ManifestHash,
    ResultShape Shape) : IGovernedCapability
{
    /// <summary>Data classes written (defaults to the data classes for a writing tool).</summary>
    public IReadOnlyList<string> DataClassesWritten =>
        Governance.DataClassesWritten ?? (Governance.Writes ? Governance.DataClasses : []);

    /// <summary>Data classes of the identifiers the result may carry, which leave only when the caller may re-identify.</summary>
    public IReadOnlySet<string> IdentifierClasses { get; } = Shape.Identifiers().Select(i => i.DataClass).ToHashSet(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Kind => CapabilityKinds.Tool;

    /// <inheritdoc />
    public string Method => "tools/call";

    /// <inheritdoc />
    public IReadOnlyList<string> DataClasses => Governance.DataClasses;

    /// <inheritdoc />
    public string RequiredScope => Governance.RequiredScope;

    /// <inheritdoc />
    public int CallsPerMinute => Governance.CallsPerMinute;
}

/// <summary>
/// The connector's governed tools, built once at startup from the tool types registered with
/// <c>WithGovernedTools</c>. Building fails, and the connector does not start, when any tool lacks governance, an output
/// schema or a valid projection or identifier rule (tool-metadata, MS-10 "build fails on any tool missing scope or limit
/// metadata", GR-07).
/// </summary>
public sealed class ToolCatalog
{
    private readonly IReadOnlyDictionary<string, ToolDescriptor> _tools;

    /// <summary>
    /// Builds the catalog.
    /// </summary>
    /// <param name="tools">The MCP SDK's tools.</param>
    /// <param name="types">Tool types registered with <c>WithGovernedTools</c>.</param>
    /// <exception cref="InvalidOperationException">When a tool is not fully governed.</exception>
    public ToolCatalog(IEnumerable<McpServerTool> tools, IEnumerable<GovernedToolType> types)
    {
        var methods = types
            .SelectMany(t => t.Type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Select(m => (Method: m, Attribute: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(m => m.Attribute is not null)
            .ToList();
        var errors = new List<string>();
        var named = methods.Where(m => string.IsNullOrWhiteSpace(m.Attribute!.Name)).Select(m => $"{m.Method.DeclaringType?.Name}.{m.Method.Name}: tools must set an explicit Name.");
        errors.AddRange(named);

        var descriptors = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            var name = tool.ProtocolTool.Name;
            var method = methods.FirstOrDefault(m => m.Attribute!.Name == name).Method;
            if (method is null)
            {
                errors.Add($"{name}: register tools with WithGovernedTools so their governance is checked.");
                continue;
            }

            if (Describe(tool, method, errors) is { } descriptor) descriptors[name] = descriptor;
        }

        if (errors.Count > 0) throw new InvalidOperationException("Ungoverned tools:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
        _tools = descriptors;
    }

    /// <summary>All governed tools, by name.</summary>
    public IReadOnlyCollection<ToolDescriptor> Tools => (IReadOnlyCollection<ToolDescriptor>)_tools.Values;

    /// <summary>
    /// Finds a tool.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <returns>The tool, or <c>null</c>.</returns>
    public ToolDescriptor? Find(string name) => _tools.GetValueOrDefault(name);

    /// <summary>
    /// Describes one tool, or records why it cannot be governed.
    /// </summary>
    private static ToolDescriptor? Describe(McpServerTool tool, MethodInfo method, List<string> errors)
    {
        var name = tool.ProtocolTool.Name;
        var before = errors.Count;
        var governance = method.GetCustomAttribute<ToolGovernanceAttribute>();
        if (governance is null)
        {
            errors.Add($"{name}: [ToolGovernance] is required (data classes, scope, writes, idempotent, rate limit).");
            return null;
        }

        if (governance.DataClasses.Count == 0 || governance.DataClasses.Any(string.IsNullOrWhiteSpace)) errors.Add($"{name}: declare at least one data class, none blank.");
        if (string.IsNullOrWhiteSpace(governance.RequiredScope)) errors.Add($"{name}: a required scope is mandatory.");
        if (governance.CallsPerMinute <= 0) errors.Add($"{name}: the rate limit must be positive.");
        if (!governance.Writes && governance.DataClassesWritten is { Length: > 0 }) errors.Add($"{name}: a tool that does not write cannot declare data classes written.");
        if (string.IsNullOrWhiteSpace(tool.ProtocolTool.Description)) errors.Add($"{name}: a description is required.");
        if (tool.ProtocolTool.OutputSchema is not { } output) errors.Add($"{name}: set UseStructuredContent = true so the tool declares an output schema (MS-F03).");
        if (governance.Example is { } example && !IsObject(example)) errors.Add($"{name}: the example must be a JSON object.");

        var resultType = ResultType(method);
        ResultShape? shape = null;
        if (resultType is null || ResultShape.IsOpaque(resultType) || McpJsonUtilities.DefaultOptions.GetTypeInfo(resultType).Kind != JsonTypeInfoKind.Object)
        {
            errors.Add($"{name}: return a structured type (a record), so the result can be projected per persona (MS-04).");
        }
        else if (typeof(CallToolResult).IsAssignableFrom(resultType) || typeof(ContentBlock).IsAssignableFrom(resultType))
        {
            errors.Add($"{name}: return a record, not a hand-built MCP result, so the result can be projected per persona (MS-04).");
        }
        else
        {
            try
            {
                shape = ResultShape.For(resultType, McpJsonUtilities.DefaultOptions);
            }
            catch (InvalidOperationException ex)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }

        foreach (var rule in shape?.Rules() ?? [])
        {
            if (rule.Personas.Count == 0 && rule.Audience is null) errors.Add($"{name}: [VisibleTo] must name personas or an audience.");
            if (rule.Audience is { } audience && audience is not (PolicyPersonaDto.Internal or PolicyPersonaDto.External)) errors.Add($"{name}: unknown audience '{audience}'.");
        }

        foreach (var identifier in shape?.Identifiers() ?? [])
        {
            if (string.IsNullOrWhiteSpace(identifier.DataClass) || !governance.DataClasses.Contains(identifier.DataClass))
                errors.Add($"{name}: [Identifier(\"{identifier.DataClass}\")] needs its data class among the tool's data classes, so grants acknowledge it (GR-07).");
        }

        if (errors.Count > before) return null;

        var input = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        var outputSchema = JsonNode.Parse(tool.ProtocolTool.OutputSchema!.Value.GetRawText())!;
        ProjectionSchema.Relax(outputSchema, shape!);
        tool.ProtocolTool.OutputSchema = JsonDocument.Parse(outputSchema.ToJsonString()).RootElement.Clone();
        var description = tool.ProtocolTool.Description!;
        return new ToolDescriptor(name, description, input, outputSchema, governance, ToolManifestHash.Compute(name, description, input, outputSchema), shape!);
    }

    /// <summary>
    /// Returns the type a tool method produces, unwrapping tasks.
    /// </summary>
    private static Type? ResultType(MethodInfo method)
    {
        var type = method.ReturnType;
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>))) type = type.GetGenericArguments()[0];
        return type == typeof(void) || type == typeof(Task) || type == typeof(ValueTask) ? null : type;
    }

    /// <summary>
    /// Returns whether text is a JSON object.
    /// </summary>
    private static bool IsObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

