using Agent.Sdk.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddGovernedAgent();

var app = builder.Build();
if (AgentCommands.TryRun(app, args, Console.Out, out var exitCode)) return exitCode;

app.MapGovernedAgent();
app.Run();
return 0;

/// <summary>
/// The agent's entry point (named so tests can host it).
/// </summary>
public partial class Program;
