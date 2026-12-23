namespace Platform.Observability;

/// <summary>
/// Telemetry settings (<c>Telemetry</c> section, ADR-0014).
/// </summary>
public sealed class TelemetryOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Telemetry";

    /// <summary>Shortest accepted HMAC key, in bytes.</summary>
    public const int MinKeyBytes = 32;

    /// <summary>Secret key for subject pseudonyms; unset omits the subject from telemetry entirely.</summary>
    public string? SubjectHmacKey { get; set; }

    /// <summary>Share of calls other than data access that are sampled (0-1); denied and failed calls are always kept.</summary>
    public double SampleRatio { get; set; } = 1.0;

    /// <summary>Value of <see cref="ContentCapture"/> that allows capture where grants and profiles permit it.</summary>
    public const string CapturePermitted = "permitted";

    /// <summary>
    /// Whether the LLM gateway may record prompts and completions on its spans: <c>never</c> (default) or
    /// <c>permitted</c> (ADR-0017 decision 8). Audit never carries content, whatever this says.
    /// </summary>
    public string ContentCapture { get; set; } = "never";

    /// <summary>Most bytes of captured content per message list; longer content is truncated.</summary>
    public int ContentCaptureMaxBytes { get; set; } = 16 * 1024;
}
