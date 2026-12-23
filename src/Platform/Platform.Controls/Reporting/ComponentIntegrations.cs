namespace Platform.Controls.Reporting;

/// <summary>
/// The optional dependencies a component was configured with (ADR-0011 decision 4), shown in the effective-controls
/// report so evidence states whether enforcement was governed (e.g. by the registry) or standalone.
/// </summary>
/// <param name="Choices">Integration name to the configured choice (e.g. <c>policy: registry</c>).</param>
public sealed record ComponentIntegrations(IReadOnlyDictionary<string, string> Choices);
