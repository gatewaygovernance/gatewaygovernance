namespace LlmGateway.Pipeline;

/// <summary>
/// The gateway's dependencies, named explicitly (ADR-0011 decision 4, ADR-0017 decision 11, section
/// <c>Integrations</c>). Each is required: a dropped setting must never turn a governed deployment into an ungoverned
/// one, and contradictory settings refuse startup.
/// </summary>
public sealed class LlmIntegrations
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Integrations";

    /// <summary>From the AI Registry.</summary>
    public const string Registry = "registry";

    /// <summary>From a mounted file (no registry).</summary>
    public const string File = "file";

    /// <summary>The guardrail library, in process.</summary>
    public const string Library = "library";

    /// <summary>The guardrail service (<c>Guardrail.Api</c>).</summary>
    public const string Service = "service";

    /// <summary>Budget counters in PostgreSQL.</summary>
    public const string Postgres = "postgres";

    /// <summary>Budget counters in memory (development only).</summary>
    public const string Memory = "memory";

    /// <summary>Where policy and the model allowlist come from: <c>registry</c> or <c>file</c>.</summary>
    public string? Policy { get; set; }

    /// <summary>Policy file, with <c>Policy: file</c> only.</summary>
    public string? PolicyFile { get; set; }

    /// <summary>How virtual keys are checked: <c>registry</c> (introspection) or <c>file</c>.</summary>
    public string? Credentials { get; set; }

    /// <summary>Key file, with <c>Credentials: file</c> only.</summary>
    public string? CredentialsFile { get; set; }

    /// <summary>Guardrail: <c>library</c> or <c>service</c>.</summary>
    public string? Guardrail { get; set; }

    /// <summary>Budget store: <c>postgres</c> or <c>memory</c>.</summary>
    public string? Budgets { get; set; }

    /// <summary>
    /// Checks the settings are present and agree with each other.
    /// </summary>
    /// <param name="registryBaseUrl">Configured <c>Registry:BaseUrl</c>, if any.</param>
    /// <param name="production">Whether the gateway runs in production.</param>
    /// <exception cref="InvalidOperationException">On a missing, unknown or contradictory setting.</exception>
    public void Validate(string? registryBaseUrl, bool production)
    {
        var problems = new List<string?>
        {
            Source(nameof(Policy), Policy, nameof(PolicyFile), PolicyFile),
            Source(nameof(Credentials), Credentials, nameof(CredentialsFile), CredentialsFile),
            OneOf(nameof(Guardrail), Guardrail, Library, Service),
            OneOf(nameof(Budgets), Budgets, Postgres, Memory),
            production && Budgets == Memory ? $"{SectionName}:{nameof(Budgets)}: '{Memory}' is refused in production." : null,
        };

        var usesRegistry = Policy == Registry || Credentials == Registry;
        var registryConfigured = !string.IsNullOrWhiteSpace(registryBaseUrl);
        if (usesRegistry && !registryConfigured) problems.Add($"{SectionName}: the registry is selected but Registry:BaseUrl is not set.");
        if (!usesRegistry && registryConfigured) problems.Add($"{SectionName}: Registry:BaseUrl is set but nothing uses the registry; remove one so the sources are unambiguous.");

        var found = problems.OfType<string>().ToList();
        if (found.Count > 0) throw new InvalidOperationException(string.Join(" ", found));
    }

    /// <summary>
    /// Returns the integrations as reported in the effective-controls report.
    /// </summary>
    /// <returns>Integration name to choice.</returns>
    public IReadOnlyDictionary<string, string> Describe() => new Dictionary<string, string>
    {
        ["policy"] = Policy ?? "unset",
        ["credentials"] = Credentials ?? "unset",
        ["guardrail"] = Guardrail ?? "unset",
        ["budgets"] = Budgets ?? "unset",
    };

    /// <summary>
    /// Checks a registry-or-file source and its file setting.
    /// </summary>
    private static string? Source(string name, string? value, string fileName, string? file) => value switch
    {
        null or "" => $"{SectionName}:{name} is required: set '{Registry}' or '{File}'.",
        Registry when file is not null => $"{SectionName}:{fileName} is set but {name} is '{Registry}'.",
        File when string.IsNullOrWhiteSpace(file) => $"{SectionName}:{fileName} is required with {name}: '{File}'.",
        Registry or File => null,
        _ => $"{SectionName}:{name} '{value}' is not '{Registry}' or '{File}'.",
    };

    /// <summary>
    /// Checks a setting is one of two values.
    /// </summary>
    private static string? OneOf(string name, string? value, string first, string second) =>
        value == first || value == second ? null : $"{SectionName}:{name} is required: set '{first}' or '{second}'.";
}
