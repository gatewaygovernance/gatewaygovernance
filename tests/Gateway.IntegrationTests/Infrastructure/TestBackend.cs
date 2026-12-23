using System.Collections.Concurrent;
using System.Text.Json;
using Gateway.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Platform.Policy;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// A real MCP server built with the official C# SDK (streamable HTTP, both protocol eras), hosted in-process. It
/// advertises exactly the <see cref="TestCatalog"/> definitions (so pinned manifests verify), records the credential
/// and protocol headers it receives, can tamper with a tool's advertised description (rug-pull tests), can be switched
/// off (partial-failure tests), can behave as a legacy-only server, and can ask for input (multi round-trip tests).
/// </summary>
public sealed class TestBackend : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, string> _tamperedDescriptions = new(StringComparer.Ordinal);

    /// <summary>
    /// Wraps the running application.
    /// </summary>
    private TestBackend(WebApplication app)
    {
        _app = app;
    }

    /// <summary>Credential headers seen on each request (Authorization, X-Subject-Token, X-Agent-Principal).</summary>
    public ConcurrentQueue<(string? Authorization, string? SubjectToken, string? AgentPrincipal)> Requests { get; } = new();

    /// <summary>Tool calls received (tool name and raw arguments).</summary>
    public ConcurrentQueue<(string Tool, string Arguments)> Calls { get; } = new();

    /// <summary>When set, every request fails with 503 (simulated outage).</summary>
    public bool Down { get; set; }

    /// <summary>When set, a tool call with a progress token reports one progress notification per message first (MS-N07).</summary>
    public IReadOnlyList<string>? ProgressMessages { get; set; }

    /// <summary>W3C <c>traceparent</c> headers received, in order (EP-I01).</summary>
    public ConcurrentQueue<string> TraceParents { get; } = new();

    /// <summary>Optional structured result returned by every tool call (for output schema tests).</summary>
    public JsonElement? StructuredResult { get; set; }

    /// <summary>Protocol headers seen on each request (MCP-Protocol-Version, Mcp-Method, Mcp-Session-Id).</summary>
    public ConcurrentQueue<(string ProtocolVersion, string Method, string SessionId)> Protocols { get; } = new();

    /// <summary>When set, the server refuses modern (2026-07-28) requests as a legacy-only server would (400, no JSON-RPC body).</summary>
    public bool LegacyOnly { get; set; }

    /// <summary>When set, a tool call that returns a result asks for input instead (multi round-trip tests).</summary>
    public Func<CallToolRequestParams, InputRequiredResult?>? InputRequired { get; set; }

    /// <summary>Retries received: the request state and input responses (JSON) each carried.</summary>
    public ConcurrentQueue<(string? RequestState, string? InputResponses)> Retries { get; } = new();

    /// <summary>Prompt retrievals and resource reads received (method and prompt name or URI).</summary>
    public ConcurrentQueue<(string Method, string Target)> Reads { get; } = new();

    /// <summary>When set, every rendered prompt message has this text (prompt-injection tests).</summary>
    public string? PromptText { get; set; }

    /// <summary>When set, resource reads return an extra item at this URI (scope tests).</summary>
    public string? ExtraContentUri { get; set; }

    /// <summary>
    /// Starts a backend.
    /// </summary>
    /// <returns>The running backend.</returns>
    public static async Task<TestBackend> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        TestBackend? backend = null;
        builder.Services.AddMcpServer().WithHttpTransport()
            .WithListToolsHandler((_, _) => ValueTask.FromResult(new ListToolsResult { Tools = backend!.Advertised() }))
            .WithCallToolHandler(async (request, cancellationToken) =>
            {
                if (backend!.ProgressMessages is { } messages && request.Params?.ProgressToken is { } token)
                {
                    for (var i = 0; i < messages.Count; i++)
                    {
                        await request.Server.NotifyProgressAsync(token, new ProgressNotificationValue { Progress = i + 1, Total = messages.Count, Message = messages[i] }, cancellationToken: cancellationToken);
                    }
                }

                return backend.Call(request.Params!);
            })
            .WithListPromptsHandler((_, _) => ValueTask.FromResult(new ListPromptsResult { Prompts = backend!.AdvertisedPrompts() }))
            .WithGetPromptHandler((request, _) => ValueTask.FromResult(backend!.GetPrompt(request.Params!)))
            .WithListResourcesHandler((_, _) => ValueTask.FromResult(new ListResourcesResult { Resources = backend!.AdvertisedResources() }))
            .WithListResourceTemplatesHandler((_, _) => ValueTask.FromResult(new ListResourceTemplatesResult { ResourceTemplates = backend!.AdvertisedTemplates() }))
            .WithReadResourceHandler((request, _) => ValueTask.FromResult(backend!.Read(request.Params!)));
        var app = builder.Build();
        backend = new TestBackend(app);
        app.Use(async (context, next) =>
        {
            if (backend.Down)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            var headers = context.Request.Headers;
            backend.TraceParents.Enqueue(headers["traceparent"].ToString());
            backend.Requests.Enqueue((headers.Authorization.ToString(), headers["X-Subject-Token"].ToString(), headers["X-Agent-Principal"].ToString()));
            var version = headers["MCP-Protocol-Version"].ToString();
            backend.Protocols.Enqueue((version, headers["Mcp-Method"].ToString(), headers["Mcp-Session-Id"].ToString()));
            if (backend.LegacyOnly && string.CompareOrdinal(version, "2026-07-28") >= 0)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("Bad Request: No valid session ID provided");
                return;
            }

            await next();
        });
        app.MapMcp("/mcp");
        await app.StartAsync();
        return backend;
    }

    /// <summary>
    /// Makes the backend advertise a different description for a tool (a rug pull).
    /// </summary>
    /// <param name="tool">Tool name.</param>
    /// <param name="description">New description.</param>
    public void Tamper(string tool, string description) => _tamperedDescriptions[tool] = description;

    /// <summary>
    /// Creates an HTTP handler that sends requests to this in-process backend.
    /// </summary>
    /// <returns>The handler.</returns>
    public HttpMessageHandler CreateHandler() => _app.GetTestServer().CreateHandler();

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>
    /// The advertised tools: the catalog definitions, with any tampering applied.
    /// </summary>
    private List<Tool> Advertised() => TestCatalog.All.Select(t => new Tool
    {
        Name = t.Name,
        Description = _tamperedDescriptions.GetValueOrDefault(t.Name, t.Description),
        InputSchema = JsonDocument.Parse(t.InputSchema).RootElement.Clone(),
        OutputSchema = t.OutputSchema is null ? null : JsonDocument.Parse(t.OutputSchema).RootElement.Clone(),
    }).ToList();

    /// <summary>
    /// The advertised prompts: the catalog definitions, with any tampering applied.
    /// </summary>
    private List<Prompt> AdvertisedPrompts() => TestCatalog.Prompts.Select(p => new Prompt
    {
        Name = p.Name,
        Description = _tamperedDescriptions.GetValueOrDefault(p.Name, p.Description ?? string.Empty),
        Arguments = p.Arguments.Select(a => new PromptArgument { Name = a.Name, Description = a.Description, Required = a.Required }).ToList(),
    }).ToList();

    /// <summary>
    /// The advertised static resources.
    /// </summary>
    private List<Resource> AdvertisedResources() => TestCatalog.Resources.Where(r => r.Uri is not null).Select(r => new Resource
    {
        Uri = r.Uri!,
        Name = r.Name,
        Description = _tamperedDescriptions.GetValueOrDefault(r.Name, r.Description ?? string.Empty),
        MimeType = r.MimeType,
    }).ToList();

    /// <summary>
    /// The advertised resource templates.
    /// </summary>
    private List<ResourceTemplate> AdvertisedTemplates() => TestCatalog.Resources.Where(r => r.UriTemplate is not null).Select(r => new ResourceTemplate
    {
        UriTemplate = r.UriTemplate!,
        Name = r.Name,
        Description = _tamperedDescriptions.GetValueOrDefault(r.Name, r.Description ?? string.Empty),
        MimeType = r.MimeType,
    }).ToList();

    /// <summary>
    /// Renders a prompt with canned text (or <see cref="PromptText"/>).
    /// </summary>
    private GetPromptResult GetPrompt(GetPromptRequestParams request)
    {
        Reads.Enqueue(("prompts/get", request.Name));
        var argument = request.Arguments?.Values.FirstOrDefault().ToString() ?? "(none)";
        return new GetPromptResult
        {
            Description = "Claim summary prompt.",
            Messages = [new PromptMessage { Role = Role.User, Content = new TextContentBlock { Text = PromptText ?? $"Summarize claim {argument} for a pharmacist in two sentences." } }],
        };
    }

    /// <summary>
    /// Reads a resource with canned, synthetic contents.
    /// </summary>
    private ReadResourceResult Read(ReadResourceRequestParams request)
    {
        Reads.Enqueue(("resources/read", request.Uri));
        var text = request.Uri.StartsWith("members://", StringComparison.Ordinal)
            ? "Member record: eligible through 2026-12-31. DOB: 04/12/1961"
            : $"Record {request.Uri}: status paid";
        List<ResourceContents> contents = [new TextResourceContents { Uri = request.Uri, MimeType = "text/plain", Text = text }];
        if (ExtraContentUri is { } extra) contents.Add(new TextResourceContents { Uri = extra, MimeType = "text/plain", Text = "Another member's record." });
        return new ReadResourceResult { Contents = contents };
    }

    /// <summary>
    /// Runs a tool with canned, synthetic data.
    /// </summary>
    private CallToolResult Call(CallToolRequestParams request)
    {
        var arguments = request.Arguments ?? new Dictionary<string, JsonElement>();
        if (request.RequestState is not null || request.InputResponses is not null)
        {
            Retries.Enqueue((request.RequestState, request.InputResponses is null ? null : JsonSerializer.Serialize(request.InputResponses, ModelContextProtocol.McpJsonUtilities.DefaultOptions)));
        }

        if (InputRequired?.Invoke(request) is { } inputRequired) throw new InputRequiredException(inputRequired);
        Calls.Enqueue((request.Name, JsonSerializer.Serialize(arguments)));
        string Argument(string name) => arguments.TryGetValue(name, out var value) ? value.ToString() : string.Empty;
        var text = request.Name switch
        {
            "claims_lookup" => $"Claim {Argument("claimId")}: status paid, amount 42.10",
            "formulary_search" => $"NDC {Argument("ndc")}: tier 2",
            "member_profile" => $"Member ID {Argument("memberId")} eligible through 2026-12-31. DOB: 04/12/1961",
            "member_contact" => $"Member {Argument("memberId")} prefers e-mail: pat.member@example.com",
            "card_transaction" => $"Transaction {Argument("transactionId")}: 42.10 USD on card 4111 1111 1111 1111, approved",
            "claim_status" => $"Claim {Argument("claimId")} status",
            _ => throw new InvalidOperationException($"Unknown tool {request.Name}."),
        };
        var structured = request.Name == "claim_status" ? StructuredResult ?? JsonDocument.Parse("""{"status":"paid"}""").RootElement.Clone() : (JsonElement?)null;
        return new CallToolResult { Content = [new TextContentBlock { Text = text }], StructuredContent = structured };
    }
}
