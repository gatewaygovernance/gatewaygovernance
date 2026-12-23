using Observability.Api.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddObservabilityService();

var app = builder.Build();
app.UseObservabilityService();
await app.RunAsync();

/// <summary>
/// Control-plane entry point. Declared partial and public so integration tests can host it with WebApplicationFactory.
/// </summary>
public partial class Program;
