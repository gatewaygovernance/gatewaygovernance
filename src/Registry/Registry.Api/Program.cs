using Platform.Controls.Hosting;
using Registry.Api.Hosting;
using Registry.Infrastructure.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
builder.AddRegistryApi();

var app = builder.Build();
if (ControlsCommand.IsRequested(args)) return ControlsCommand.Run(app.Services, args, Console.Out);

app.UseRegistryApi();

await app.Services.InitializeRegistryAsync(app.Configuration.GetValue<bool>("Registry:ApplyMigrationsOnStartup"));
await app.RunAsync();
return 0;

/// <summary>
/// Registry API entry point. Declared partial and public so integration tests can host it with WebApplicationFactory.
/// </summary>
public partial class Program;
