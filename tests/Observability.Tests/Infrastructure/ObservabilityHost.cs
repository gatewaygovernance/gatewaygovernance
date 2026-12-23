using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Observability.Core.Directory;
using Observability.Core.Storage;
using OpenTelemetry.Proto.Collector.Trace.V1;
using Platform.Alerts;
using Platform.Audit;
using Platform.Audit.Transports;
using Platform.Testing;

namespace Observability.Tests.Infrastructure;

/// <summary>
/// The control plane in process over a real PostgreSQL schema of its own, with an in-process token issuer, an
/// in-memory registry, captured alerts and an in-memory audit transport. Background jobs are off; tests run them.
/// </summary>
public sealed class ObservabilityHost : WebApplicationFactory<Program>
{
    public const string Issuer = "https://issuer.observability.test";
    public const string Audience = "observability";
    public const string Collector = "otel-collector";

    private readonly Dictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _services;

    public ObservabilityHost()
        : this(null, null)
    {
    }

    internal ObservabilityHost(Dictionary<string, string?>? settings, Action<IServiceCollection>? services = null)
    {
        _settings = settings ?? [];
        _services = services;
    }

    public TestIssuer Tokens { get; } = new(Issuer);

    public FakeDirectory Directory { get; } = new();

    public CapturingAlerts Alerts { get; } = new();

    public IObservabilityStore Store => Services.GetRequiredService<IObservabilityStore>();

    public IReadOnlyList<AuditEvent> Audit => Services.GetRequiredKeyedService<InMemoryEventTransport>("Audit").Delivered.ToList();

    /// <summary>
    /// A client whose token carries the roles.
    /// </summary>
    public HttpClient As(string subject, params string[] roles)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Tokens.Token(subject, Audience, new Dictionary<string, object> { ["roles"] = roles }));
        return client;
    }

    /// <summary>
    /// Sends an export as the platform collector and checks it was accepted.
    /// </summary>
    internal async Task IngestAsync(ExportTraceServiceRequest request)
    {
        using var response = await As(Collector, "Observability.Ingest").PostAsync("/v1/traces", Otlp.Protobuf(request));
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Waits for an audit event.
    /// </summary>
    public async Task<AuditEvent> AuditEventAsync(Func<AuditEvent, bool> match)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            if (Audit.LastOrDefault(match) is { } found) return found;
            await Task.Delay(10);
        }

        throw new TimeoutException("No matching audit event was delivered.");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Observability"] = Database.ConnectionString(),
            ["Observability:Schema"] = $"obs_{Guid.NewGuid():N}",
            ["Observability:Jobs:Enabled"] = "false",
            ["Authentication:Authority"] = Issuer,
            ["Authentication:Audience"] = Audience,
            ["Audit:Transport"] = "InMemory",
            ["Audit:FlushInterval"] = "00:00:00.010",
            ["Messaging:Provider"] = "InMemory",
            ["State:Store"] = "InMemory",
            ["Registry:BaseUrl"] = "https://registry.test",
            ["Registry:AuthMode"] = "None",
        };
        foreach (var (key, value) in _settings) settings[key] = value;
        foreach (var (key, value) in settings) builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt => jwt.BackchannelHttpHandler = new TestIssuers(Tokens));
            services.AddSingleton<IAgentDirectory>(Directory);
            services.AddSingleton<ISponsorAlertPublisher>(Alerts);
            _services?.Invoke(services);
        });
    }
}
