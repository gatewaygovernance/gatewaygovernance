using System.Reflection;
using ModelContextProtocol.Server;
using Platform.Policy;
using Platform.Security.Manifests;
using Platform.Security.Mcp;

namespace McpServer.Sdk.Governance;

/// <summary>
/// One governed prompt (MS-F05): its MCP definition, its governance and the manifest hash the catalog must pin.
/// </summary>
/// <param name="Name">Prompt name.</param>
/// <param name="Description">Description.</param>
/// <param name="Arguments">Declared arguments.</param>
/// <param name="Governance">Governance.</param>
/// <param name="ManifestHash">Hash of name, description and arguments (ADR-0010).</param>
public sealed record PromptDescriptor(string Name, string Description, IReadOnlyList<PromptArgumentManifest> Arguments, ContextGovernanceAttribute Governance, string ManifestHash)
    : IGovernedCapability
{
    /// <inheritdoc />
    public string Kind => CapabilityKinds.Prompt;

    /// <inheritdoc />
    public string Method => "prompts/get";

    /// <inheritdoc />
    public IReadOnlyList<string> DataClasses => Governance.DataClasses;

    /// <inheritdoc />
    public string RequiredScope => Governance.RequiredScope;

    /// <inheritdoc />
    public int CallsPerMinute => Governance.CallsPerMinute;
}

/// <summary>
/// One governed resource or resource template (MS-F05): its MCP definition, its governance and the manifest hash the
/// catalog must pin.
/// </summary>
/// <param name="Name">Resource name.</param>
/// <param name="Uri">Static URI, for a resource.</param>
/// <param name="UriTemplate">URI template, for a template.</param>
/// <param name="Description">Description.</param>
/// <param name="MimeType">MIME type.</param>
/// <param name="Governance">Governance.</param>
/// <param name="ManifestHash">Hash of name, URI or template, description and MIME type (ADR-0010).</param>
public sealed record ResourceDescriptor(string Name, string? Uri, string? UriTemplate, string Description, string? MimeType, ContextGovernanceAttribute Governance, string ManifestHash)
    : IGovernedCapability
{
    /// <inheritdoc />
    public string Kind => CapabilityKinds.Resource;

    /// <inheritdoc />
    public string Method => "resources/read";

    /// <inheritdoc />
    public IReadOnlyList<string> DataClasses => Governance.DataClasses;

    /// <inheritdoc />
    public string RequiredScope => Governance.RequiredScope;

    /// <inheritdoc />
    public int CallsPerMinute => Governance.CallsPerMinute;

    /// <summary>
    /// Whether a requested URI is this resource: the static URI exactly, or a match of the template whose variables
    /// each cover one safe path segment, as the gateway matches them.
    /// </summary>
    /// <param name="uri">Requested URI.</param>
    /// <returns><c>true</c> when it matches.</returns>
    public bool Matches(string uri) => Uri is not null ? string.Equals(Uri, uri, StringComparison.Ordinal) : UriTemplates.Matches(UriTemplate!, uri);
}

/// <summary>
/// A prompt or resource type registered with <c>WithGovernedPrompts</c> or <c>WithGovernedResources</c>.
/// </summary>
/// <param name="Type">The type.</param>
public sealed record GovernedContextType(Type Type);

/// <summary>
/// The connector's governed prompts and resources (MS-F05), built once at startup. Building fails, and the connector
/// does not start, when any of them lacks governance, an explicit name or a description, a resource's URI is not one
/// the gateway can check (ADR-0010), two resource templates overlap, or one declares a data class the connector's tools
/// mark as identifiers (GR-07).
/// </summary>
public sealed class ContextCatalog
{
    private readonly IReadOnlyDictionary<string, PromptDescriptor> _prompts;
    private readonly IReadOnlyList<ResourceDescriptor> _resources;

    /// <summary>
    /// Builds the catalog.
    /// </summary>
    /// <param name="prompts">The MCP SDK's prompts.</param>
    /// <param name="resources">The MCP SDK's resources.</param>
    /// <param name="types">Types registered with <c>WithGovernedPrompts</c> or <c>WithGovernedResources</c>.</param>
    /// <param name="tools">The connector's tools, whose identifier data classes prompts and resources may not declare.</param>
    /// <exception cref="InvalidOperationException">When a prompt or resource is not fully governed.</exception>
    public ContextCatalog(IEnumerable<McpServerPrompt> prompts, IEnumerable<McpServerResource> resources, IEnumerable<GovernedContextType> types, ToolCatalog tools)
    {
        var methods = types.SelectMany(t => t.Type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)).ToList();
        var promptMethods = methods.Select(m => (Method: m, Attribute: m.GetCustomAttribute<McpServerPromptAttribute>())).Where(m => m.Attribute is not null).ToList();
        var resourceMethods = methods.Select(m => (Method: m, Attribute: m.GetCustomAttribute<McpServerResourceAttribute>())).Where(m => m.Attribute is not null).ToList();
        var errors = new List<string>();
        errors.AddRange(promptMethods.Where(m => string.IsNullOrWhiteSpace(m.Attribute!.Name)).Select(m => $"{m.Method.Name}: prompts must set an explicit Name."));
        errors.AddRange(resourceMethods.Where(m => string.IsNullOrWhiteSpace(m.Attribute!.Name)).Select(m => $"{m.Method.Name}: resources must set an explicit Name."));

        var described = new Dictionary<string, PromptDescriptor>(StringComparer.Ordinal);
        foreach (var prompt in prompts)
        {
            var definition = prompt.ProtocolPrompt;
            var method = promptMethods.FirstOrDefault(m => m.Attribute!.Name == definition.Name).Method;
            if (Governance(definition.Name, "prompt", method, definition.Description, errors) is not { } governance) continue;
            var arguments = (definition.Arguments ?? []).Select(a => new PromptArgumentManifest(a.Name, a.Description, a.Required == true)).ToList();
            described[definition.Name] = new PromptDescriptor(
                definition.Name, definition.Description!, arguments, governance, PromptManifestHash.Compute(definition.Name, definition.Description, arguments));
        }

        var listed = new List<ResourceDescriptor>();
        foreach (var resource in resources)
        {
            var template = resource.ProtocolResourceTemplate;
            var method = resourceMethods.FirstOrDefault(m => m.Attribute!.Name == template.Name).Method;
            if (Governance(template.Name, "resource", method, template.Description, errors) is not { } governance) continue;
            string? uri = resource.IsTemplated ? null : resource.ProtocolResource!.Uri;
            string? uriTemplate = resource.IsTemplated ? template.UriTemplate : null;
            if (uri is not null && !AbsoluteUris.IsAbsolute(uri)) errors.Add($"{template.Name}: the resource URI must be absolute.");
            if (uriTemplate is not null && !UriTemplates.IsSupported(uriTemplate, out var problem)) errors.Add($"{template.Name}: the URI template is not supported: {problem}.");
            listed.Add(new ResourceDescriptor(
                template.Name, uri, uriTemplate, template.Description!, template.MimeType, governance,
                ResourceManifestHash.Compute(template.Name, uri, uriTemplate, template.Description, template.MimeType)));
        }

        errors.AddRange(Overlapping(listed));
        errors.AddRange(IdentifyingClasses([.. described.Values, .. listed], tools));
        if (errors.Count > 0) throw new InvalidOperationException("Ungoverned prompts or resources:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
        _prompts = described;
        _resources = [.. listed.OrderBy(r => r.UriTemplate is null ? 0 : 1)];
    }

    /// <summary>All governed prompts.</summary>
    public IReadOnlyCollection<PromptDescriptor> Prompts => (IReadOnlyCollection<PromptDescriptor>)_prompts.Values;

    /// <summary>All governed resources and templates.</summary>
    public IReadOnlyList<ResourceDescriptor> Resources => _resources;

    /// <summary>
    /// Finds a prompt.
    /// </summary>
    /// <param name="name">Prompt name.</param>
    /// <returns>The prompt, or <c>null</c>.</returns>
    public PromptDescriptor? FindPrompt(string name) => _prompts.GetValueOrDefault(name);

    /// <summary>
    /// Finds the resource a URI names: a static resource first, then a template.
    /// </summary>
    /// <param name="uri">Requested URI.</param>
    /// <returns>The resource, or <c>null</c>.</returns>
    public ResourceDescriptor? FindResource(string uri) => _resources.FirstOrDefault(r => r.Matches(uri));

    /// <summary>
    /// Refuses resource templates that can match the same URI: which one serves it would depend on matching order,
    /// and the resource authorized must be the resource read.
    /// </summary>
    private static IEnumerable<string> Overlapping(List<ResourceDescriptor> resources)
    {
        var templates = resources.Where(r => r.UriTemplate is not null).ToList();
        for (var i = 0; i < templates.Count; i++)
        {
            for (var j = i + 1; j < templates.Count; j++)
            {
                if (UriTemplateOverlap.Overlaps(templates[i].UriTemplate!, templates[j].UriTemplate!))
                    yield return $"{templates[i].Name}, {templates[j].Name}: the URI templates overlap; make each URI match one resource only.";
            }
        }
    }

    /// <summary>
    /// Refuses a prompt or resource declaring a data class that marks identifiers on this connector: prompts and
    /// resources are never de-identified, so data of that class must come through a tool (GR-07).
    /// </summary>
    private static IEnumerable<string> IdentifyingClasses(IEnumerable<IGovernedCapability> capabilities, ToolCatalog tools)
    {
        var identifying = tools.Tools.SelectMany(t => t.IdentifierClasses).ToHashSet(StringComparer.Ordinal);
        return capabilities.SelectMany(c => c.DataClasses.Where(identifying.Contains).Select(dataClass =>
            $"{c.Name}: data class '{dataClass}' marks identifiers on this connector, and prompts and resources are never de-identified; serve it through a tool (GR-07)."));
    }

    /// <summary>
    /// Reads and checks one prompt's or resource's governance, or records why it cannot be governed.
    /// </summary>
    private static ContextGovernanceAttribute? Governance(string name, string kind, MethodInfo? method, string? description, List<string> errors)
    {
        if (method is null)
        {
            errors.Add($"{name}: register {kind}s with WithGoverned{(kind == "prompt" ? "Prompts" : "Resources")} so their governance is checked.");
            return null;
        }

        var governance = method.GetCustomAttribute<ContextGovernanceAttribute>();
        if (governance is null)
        {
            errors.Add($"{name}: [ContextGovernance] is required (data classes, scope, rate limit).");
            return null;
        }

        var before = errors.Count;
        if (governance.DataClasses.Count == 0 || governance.DataClasses.Any(string.IsNullOrWhiteSpace)) errors.Add($"{name}: declare at least one data class, none blank.");
        if (string.IsNullOrWhiteSpace(governance.RequiredScope)) errors.Add($"{name}: a required scope is mandatory.");
        if (governance.CallsPerMinute <= 0) errors.Add($"{name}: the rate limit must be positive.");
        if (string.IsNullOrWhiteSpace(description)) errors.Add($"{name}: a description is required.");
        return errors.Count > before ? null : governance;
    }
}
