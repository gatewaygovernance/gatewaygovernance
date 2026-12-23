using Gateway.Host;
using Platform.Controls.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddMcpGateway();

var app = builder.Build();
if (ControlsCommand.IsRequested(args)) return ControlsCommand.Run(app.Services, args, Console.Out);

app.UseMcpGateway();
await app.RunAsync();
return 0;

/// <summary>
/// MCP Gateway entry point. Declared partial and public so integration tests can host it with WebApplicationFactory.
/// </summary>
public partial class Program;
