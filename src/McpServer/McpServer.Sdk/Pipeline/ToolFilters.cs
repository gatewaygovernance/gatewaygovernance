using System.Text.Json;
using System.Text.Json.Nodes;
using McpServer.Sdk.Authorization;
using McpServer.Sdk.Errors;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Projection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Sdk.Pipeline;

/// <summary>
/// The tool request filters: <c>tools/call</c> runs only for a call the guard authorized, with its result projected per
/// persona and de-identified before it leaves the connector (MS-04, GR-07); <c>tools/list</c> shows only the tools the
/// caller may call.
/// </summary>
public static class ToolFilters
{
    /// <summary>
    /// Runs one authorized tool call.
    /// </summary>
    /// <param name="next">The tool.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Call(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            var call = GovernedExecution.Authorized(context.Services!, c => c is ToolDescriptor && c.Name == context.Params?.Name);
            return await GovernedExecution.RunAsync(
                context.Services!, call, () => RunAsync(next, context, cancellationToken), result => result.IsError == true ? Fail(result, call) : Project(result, call));
        };

    /// <summary>
    /// Runs the tool, turning an exception into an error result here, inside the filter, so its message never reaches
    /// the caller (the MCP SDK would otherwise put it in the result's text). Only the exception's type is logged.
    /// </summary>
    private static async Task<CallToolResult> RunAsync(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next, RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
    {
        try
        {
            return await next(context, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.Services!.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ToolFilters)).LogWarning("Tool {Tool} failed: {Error}.", context.Params?.Name, ex.GetType().Name);
            return new CallToolResult { IsError = true };
        }
    }

    /// <summary>
    /// Replaces an error result with a fixed message: an exception's text or a hand-set error result could carry
    /// regulated data, and an error is never projected. Returns <c>null</c>, so the call is audited as an error.
    /// </summary>
    private static Delivery? Fail(CallToolResult result, McpCall call)
    {
        result.StructuredContent = null;
        result.Content = [new TextContentBlock { Text = call.UpstreamFailed ? "The tool's upstream system is unavailable." : "The tool failed." }];
        return null;
    }

    /// <summary>
    /// Hides the tools the caller may not call.
    /// </summary>
    /// <param name="next">The listing.</param>
    /// <returns>The filtered handler.</returns>
    public static McpRequestHandler<ListToolsRequestParams, ListToolsResult> List(McpRequestHandler<ListToolsRequestParams, ListToolsResult> next) =>
        async (context, cancellationToken) =>
        {
            var visible = await VisibleAsync(context.Services!, context.Services!.GetRequiredService<ToolCatalog>().Tools, cancellationToken);
            var result = await next(context, cancellationToken);
            result.Tools = [.. result.Tools.Where(t => visible.Contains(t.Name))];
            return result;
        };

    /// <summary>
    /// The names of the capabilities the authenticated caller may use; none when the agent itself is refused.
    /// </summary>
    /// <param name="services">Request services.</param>
    /// <param name="capabilities">Capabilities of one kind.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Visible names.</returns>
    /// <exception cref="McpProtocolException">When the caller was not authenticated.</exception>
    internal static async Task<IReadOnlySet<string>> VisibleAsync(IServiceProvider services, IEnumerable<IGovernedCapability> capabilities, CancellationToken cancellationToken)
    {
        var http = services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext;
        var caller = McpCallGuard.CallerOf(http) ?? throw new McpProtocolException("The caller was not authenticated.", McpErrorCode.InvalidRequest);
        try
        {
            return await services.GetRequiredService<CapabilityAuthorizer>().VisibleAsync(caller, capabilities, cancellationToken);
        }
        catch (McpServerDenial)
        {
            return new HashSet<string>();
        }
    }

    /// <summary>
    /// Projects and de-identifies the structured result for the caller and rewrites the text content from it, so no
    /// unprojected copy leaves the connector.
    /// </summary>
    private static Delivery Project(CallToolResult result, McpCall call)
    {
        var tool = call.Tool;
        var delivered = call.Reidentify ? tool.DataClasses : [.. tool.DataClasses.Where(c => !tool.IdentifierClasses.Contains(c))];
        if (result.StructuredContent is not { } structured)
        {
            result.Content = [];
            return new Delivery(default, delivered);
        }

        var node = JsonNode.Parse(structured.GetRawText());
        var removed = tool.Shape.HasRules ? ResultProjector.Project(node, tool.Shape, call.Caller.Persona, call.Audience, call.Reidentify) : default;
        var json = node?.ToJsonString(McpJsonUtilities.DefaultOptions) ?? "null";
        result.StructuredContent = JsonDocument.Parse(json).RootElement.Clone();
        result.Content = [new TextContentBlock { Text = json }];
        return new Delivery(removed, delivered);
    }
}
