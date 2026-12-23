namespace Observability.Core.Ingestion;

/// <summary>
/// Control-plane settings (<c>Observability</c> section).
/// </summary>
public sealed class ObservabilityOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Observability";

    /// <summary>Six years in days: the floor for audit-relevant spans (CP-O02, AU-01).</summary>
    public const int AuditRetentionFloorDays = 2192;

    /// <summary>Days audit-relevant spans are kept.</summary>
    public int AuditRetentionDays { get; set; } = AuditRetentionFloorDays;

    /// <summary>Days other spans are kept.</summary>
    public int DebugRetentionDays { get; set; } = 30;

    /// <summary>Days captured content is kept; never longer than the span itself.</summary>
    public int ContentRetentionDays { get; set; } = 7;

    /// <summary>Largest captured prompt or completion kept, in characters.</summary>
    public int ContentMaxChars { get; set; } = 16 * 1024;

    /// <summary>Largest export body accepted, in bytes.</summary>
    public long MaxRequestBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Exports written at once; beyond this the service answers 503 with <c>Retry-After</c> (OB-N02).</summary>
    public int MaxConcurrentWrites { get; set; } = 8;

    /// <summary>Seconds an exporter is told to wait when the service is saturated.</summary>
    public int RetryAfterSeconds { get; set; } = 5;

    /// <summary>Storage price per GB-month, for the storage cost report.</summary>
    public decimal StoragePricePerGbMonth { get; set; } = 0.12m;

    /// <summary>Base URL of the control-plane runbook; alerts link to its sections.</summary>
    public string RunbookUrl { get; set; } = "docs/runbooks/observability.md";

    /// <summary>
    /// Refuses settings that would breach a requirement.
    /// </summary>
    /// <exception cref="InvalidOperationException">When a setting is out of bounds.</exception>
    public void Validate()
    {
        if (AuditRetentionDays < AuditRetentionFloorDays)
            throw new InvalidOperationException($"Observability:AuditRetentionDays must be at least {AuditRetentionFloorDays} (six years, CP-O02).");
        if (DebugRetentionDays < 1 || ContentRetentionDays < 0) throw new InvalidOperationException("Observability retention days must be positive.");
        if (ContentRetentionDays > DebugRetentionDays) throw new InvalidOperationException("Observability:ContentRetentionDays cannot exceed DebugRetentionDays.");
        if (MaxConcurrentWrites < 1) throw new InvalidOperationException("Observability:MaxConcurrentWrites must be at least 1.");
    }
}
