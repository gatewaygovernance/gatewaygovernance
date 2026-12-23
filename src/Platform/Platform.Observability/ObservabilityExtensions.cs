using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Platform.Observability.Logging;

namespace Platform.Observability;

/// <summary>
/// Registers OpenTelemetry tracing, metrics and logging with a consistent resource identity across platform services.
/// </summary>
public static class ObservabilityExtensions
{
    /// <summary>
    /// Setting that masks sensitive data in every log line, console and OTLP alike. It is always on: every host built on
    /// <see cref="AddPlatformObservability"/> refuses to start with it turned off.
    /// </summary>
    public const string RedactLogsKey = "Telemetry:RedactLogs";

    /// <summary>
    /// Refuses a configuration that turns log redaction off (LG-05, MS-12, AR-03): it is never the deployer's choice.
    /// </summary>
    /// <param name="configuration">Configuration.</param>
    /// <param name="component">Component kind, for the message.</param>
    /// <exception cref="InvalidOperationException">When redaction is turned off.</exception>
    public static void RequireRedaction(IConfiguration configuration, string component)
    {
        if (!configuration.GetValue(RedactLogsKey, true))
        {
            throw new InvalidOperationException($"{RedactLogsKey} cannot be turned off in {component}.");
        }
    }

    /// <summary>
    /// Adds OpenTelemetry with ASP.NET Core and HttpClient instrumentation plus any extra trace sources.
    /// OTLP export is enabled when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is configured; otherwise telemetry stays in-process.
    /// Log lines are masked for sensitive data (<see cref="RedactLogsKey"/>, which cannot be turned off) and written to
    /// the console as JSON with their trace id. Log scopes are not exported, because they cannot be masked.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="serviceName">Logical service name reported as <c>service.name</c>.</param>
    /// <param name="configureTracing">Optional hook to add service-specific instrumentation (e.g. Npgsql).</param>
    /// <param name="configureMetrics">Optional hook to add service-specific meters.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="InvalidOperationException">When log redaction is turned off.</exception>
    public static IServiceCollection AddPlatformObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        RequireRedaction(configuration, serviceName);
        var builder = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddSource(serviceName);
                configureTracing?.Invoke(tracing);
            })
            .WithMetrics(metrics =>
            {
                // Platform.Messaging: the integration-event transports' receive errors, in every host that subscribes.
                metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddMeter("Platform.Messaging");
                configureMetrics?.Invoke(metrics);
            })
            .WithLogging(logging => logging.AddProcessor(new RedactingLogProcessor(LogRedactor.Default)));

        services.PostConfigure<OpenTelemetryLoggerOptions>(options => options.IncludeScopes = false);
        services.AddSingleton(LogRedactor.Default);
        services.AddLogging(logging => logging.AddConsoleFormatter<RedactingConsoleFormatter, ConsoleFormatterOptions>());
        services.Configure<ConsoleLoggerOptions>(options => options.FormatterName = RedactingConsoleFormatter.FormatterName);

        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            builder.UseOtlpExporter();
        }

        return services;
    }
}
