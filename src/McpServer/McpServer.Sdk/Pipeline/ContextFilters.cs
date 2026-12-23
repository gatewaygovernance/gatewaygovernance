using McpServer.Sdk.Governance;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Sdk.Pipeline;

/// <summary>
/// The prompt and resource request filters (MS-F05, ADR-0010): <c>prompts/get</c> and <c>resources/read</c> run only
/// for a request the guard authorized, traced and audited like a tool call; the list methods show only what the caller
/// may use. The gateway inspects rendered prompts and read contents on the way back.
/// </summary>
public static class ContextFilters
{
    /// <summary>
    /// Renders one authorized prompt.
    /// </summary>
    /// <param name="next">The prompt.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<GetPromptRequestParams, GetPromptResult> Get(McpRequestHandler<GetPromptRequestParams, GetPromptResult> next) =>
        async (context, cancellationToken) =>
        {
            var call = GovernedExecution.Authorized(context.Services!, c => c is PromptDescriptor && c.Name == context.Params?.Name);
            return await GovernedExecution.RunAsync(context.Services!, call, () => next(context, cancellationToken).AsTask(), _ => new Delivery(default, call.Capability.DataClasses));
        };

    /// <summary>
    /// Reads one authorized resource: only when the resource the MCP SDK dispatches to is the one the guard
    /// authorized, so a URI that two resources match cannot be authorized as one and served by the other.
    /// </summary>
    /// <param name="next">The resource.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> Read(McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> next) =>
        async (context, cancellationToken) =>
        {
            var call = GovernedExecution.Authorized(
                context.Services!,
                c => c is ResourceDescriptor r && context.Params?.Uri is { } uri && r.Matches(uri)
                     && context.MatchedPrimitive is McpServerResource served && served.ProtocolResourceTemplate.Name == r.Name);
            return await GovernedExecution.RunAsync(context.Services!, call, () => next(context, cancellationToken).AsTask(), _ => new Delivery(default, call.Capability.DataClasses));
        };

    /// <summary>
    /// Hides the prompts the caller may not get.
    /// </summary>
    /// <param name="next">The listing.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<ListPromptsRequestParams, ListPromptsResult> ListPrompts(McpRequestHandler<ListPromptsRequestParams, ListPromptsResult> next) =>
        async (context, cancellationToken) =>
        {
            var visible = await ToolFilters.VisibleAsync(context.Services!, context.Services!.GetRequiredService<ContextCatalog>().Prompts, cancellationToken);
            var result = await next(context, cancellationToken);
            result.Prompts = [.. result.Prompts.Where(p => visible.Contains(p.Name))];
            return result;
        };

    /// <summary>
    /// Hides the static resources the caller may not read.
    /// </summary>
    /// <param name="next">The listing.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<ListResourcesRequestParams, ListResourcesResult> ListResources(McpRequestHandler<ListResourcesRequestParams, ListResourcesResult> next) =>
        async (context, cancellationToken) =>
        {
            var visible = await ToolFilters.VisibleAsync(context.Services!, context.Services!.GetRequiredService<ContextCatalog>().Resources, cancellationToken);
            var result = await next(context, cancellationToken);
            result.Resources = [.. result.Resources.Where(r => visible.Contains(r.Name))];
            return result;
        };

    /// <summary>
    /// Hides the resource templates the caller may not read.
    /// </summary>
    /// <param name="next">The listing.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<ListResourceTemplatesRequestParams, ListResourceTemplatesResult> ListTemplates(
        McpRequestHandler<ListResourceTemplatesRequestParams, ListResourceTemplatesResult> next) =>
        async (context, cancellationToken) =>
        {
            var visible = await ToolFilters.VisibleAsync(context.Services!, context.Services!.GetRequiredService<ContextCatalog>().Resources, cancellationToken);
            var result = await next(context, cancellationToken);
            result.ResourceTemplates = [.. result.ResourceTemplates.Where(t => visible.Contains(t.Name))];
            return result;
        };
}
