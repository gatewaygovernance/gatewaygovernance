using Guardrail.Api;

var builder = WebApplication.CreateBuilder(args);
builder.AddGuardrailService();

var app = builder.Build();
app.UseGuardrailService();
await app.RunAsync();

/// <summary>
/// Guardrail service entry point. Declared partial and public so integration tests can host it with WebApplicationFactory.
/// </summary>
public partial class Program;
