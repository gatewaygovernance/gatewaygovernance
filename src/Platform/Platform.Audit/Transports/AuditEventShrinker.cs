namespace Platform.Audit.Transports;

/// <summary>
/// Shrinks an audit event that is too large for its transport (an Event Hubs event is limited to 1 MB): every string is
/// cut to a bounded length and every list to a bounded count, so the who, what and decision are still delivered. Even at
/// the worst JSON escaping (six bytes a character) the shrunk event stays well under 1 MB.
/// </summary>
internal static class AuditEventShrinker
{
    /// <summary>Longest kept string field.</summary>
    internal const int MaxStringLength = 2048;

    /// <summary>Longest kept list item or dictionary key.</summary>
    internal const int MaxItemLength = 128;

    /// <summary>Most kept list items or dictionary entries.</summary>
    internal const int MaxItems = 32;

    /// <summary>
    /// Returns the event with its strings and lists bounded.
    /// </summary>
    /// <param name="e">Event.</param>
    /// <returns>The shrunk event, with the same event id.</returns>
    internal static AuditEvent Shrink(AuditEvent e) => e with
    {
        Source = Cut(e.Source)!,
        EventType = Cut(e.EventType)!,
        Decision = Cut(e.Decision)!,
        Reason = Cut(e.Reason),
        TraceId = Cut(e.TraceId),
        Environment = Cut(e.Environment),
        AgentPrincipal = Cut(e.AgentPrincipal),
        AgentProvider = Cut(e.AgentProvider),
        SubjectId = Cut(e.SubjectId),
        SubjectProvider = Cut(e.SubjectProvider),
        Persona = Cut(e.Persona),
        Method = Cut(e.Method),
        Tool = Cut(e.Tool),
        ServerKey = Cut(e.ServerKey),
        ServerVersion = Cut(e.ServerVersion),
        DataClasses = Cut(e.DataClasses),
        SensitiveCategories = Cut(e.SensitiveCategories),
        ObservedDataClasses = Cut(e.ObservedDataClasses),
        InspectionOutcome = Cut(e.InspectionOutcome),
        InspectionViolations = e.InspectionViolations.GroupBy(v => Cut(v.Key, MaxItemLength)!).Take(MaxItems).ToDictionary(g => g.Key, g => g.Sum(v => v.Value)),
        EnforcementLevel = Cut(e.EnforcementLevel),
        ComplianceProfiles = Cut(e.ComplianceProfiles),
        SourceAddress = Cut(e.SourceAddress),
        ActorId = Cut(e.ActorId),
        EntityType = Cut(e.EntityType),
        EntityId = Cut(e.EntityId),
        Before = Cut(e.Before),
        After = Cut(e.After),
        ChainHash = Cut(e.ChainHash),
        CredentialKind = Cut(e.CredentialKind),
        CredentialId = Cut(e.CredentialId),
        Operation = Cut(e.Operation),
        Model = Cut(e.Model),
        ModelVersion = Cut(e.ModelVersion),
        ProviderBinding = Cut(e.ProviderBinding),
        UpstreamModel = Cut(e.UpstreamModel),
        FinishReason = Cut(e.FinishReason),
        Currency = Cut(e.Currency),
        RequestId = Cut(e.RequestId),
        PromptVersion = Cut(e.PromptVersion),
    };

    /// <summary>
    /// Cuts a string to a length.
    /// </summary>
    private static string? Cut(string? value, int max = MaxStringLength) =>
        value is null || value.Length <= max ? value : value[..max];

    /// <summary>
    /// Bounds a list's count and its items' length.
    /// </summary>
    private static IReadOnlyList<string> Cut(IReadOnlyList<string> values) =>
        values.Count <= MaxItems && values.All(v => v.Length <= MaxItemLength)
            ? values
            : values.Take(MaxItems).Select(v => Cut(v, MaxItemLength)!).ToList();
}
