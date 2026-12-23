using LlmGateway.Host;
using Platform.Controls.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddLlmGateway();

var app = builder.Build();
if (ControlsCommand.IsRequested(args))
{
    // The pipeline validates its own files with the controls: provider bindings refuse to load when invalid.
    _ = app.Services.GetRequiredService<LlmGateway.Pipeline.Routing.BindingCatalogSource>();
    return ControlsCommand.Run(app.Services, args, Console.Out);
}

app.UseLlmGateway();
await app.RunAsync();
return 0;

/// <summary>
/// LLM Gateway entry point. Declared partial and public so integration tests can host it with WebApplicationFactory.
/// </summary>
public partial class Program;
