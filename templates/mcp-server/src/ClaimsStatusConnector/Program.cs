using ClaimsStatusConnector.Context;
using ClaimsStatusConnector.Tools;
using ClaimsStatusConnector.Upstream;
using McpServer.Sdk.Hosting;
using McpServer.Sdk.Upstream;

var builder = WebApplication.CreateBuilder(args);
builder.AddSecureMcpServer().WithGovernedTools<ClaimTools>().WithGovernedPrompts<ClaimPrompts>().WithGovernedResources<ClaimReference>();
builder.Services.AddUpstream<ClaimsApi>(new Uri(builder.Configuration["Upstream:Claims:BaseUrl"] ?? "https://claims-api.internal/"));

var app = builder.Build();
if (ConnectorCommands.TryRun(app, args, Console.Out, out var exitCode)) return exitCode;

app.MapSecureMcpServer();
app.Run();
return 0;

/// <summary>
/// The connector's entry point (named so tests can host it).
/// </summary>
public partial class Program;
