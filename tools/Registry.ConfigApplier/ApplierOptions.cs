namespace Registry.ConfigApplier;

/// <summary>
/// Settings for one applier run. The access token is read only from the environment, never from the command line,
/// so it cannot leak through process listings or shell history.
/// </summary>
/// <param name="RegistryUrl">Registry API base URL.</param>
/// <param name="AccessToken">Pipeline principal access token.</param>
/// <param name="ConfigDirectory">Root of the configuration repository (contains <c>servers/</c> and <c>contracts/</c>).</param>
/// <param name="Commit">Git commit being applied.</param>
/// <param name="MergedAt">Merge time of the commit (onboarding SLA start).</param>
/// <param name="DryRun">Validate and print the plan without writing.</param>
public sealed record ApplierOptions(
    Uri RegistryUrl,
    string AccessToken,
    string ConfigDirectory,
    string? Commit,
    DateTimeOffset? MergedAt,
    bool DryRun)
{
    /// <summary>Environment variable holding the access token.</summary>
    public const string TokenVariable = "REGISTRY_TOKEN";

    /// <summary>Environment variable naming a file that holds the access token (preferred in a cluster: not in the environment).</summary>
    public const string TokenFileVariable = "REGISTRY_TOKEN_FILE";

    /// <summary>
    /// Parses command-line arguments and environment variables.
    /// </summary>
    /// <param name="args">Arguments: <c>--registry-url</c>, <c>--config-dir</c>, <c>--dry-run</c>.</param>
    /// <returns>The options.</returns>
    /// <exception cref="ArgumentException">When a required setting is missing or the URL is not HTTPS (except localhost).</exception>
    public static ApplierOptions Parse(string[] args)
    {
        string? Value(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

        var url = new Uri(Value("--registry-url") ?? throw new ArgumentException("--registry-url is required."));
        if (url.Scheme != Uri.UriSchemeHttps && !url.IsLoopback)
        {
            throw new ArgumentException("The registry URL must use HTTPS.");
        }

        var token = Environment.GetEnvironmentVariable(TokenFileVariable) is { Length: > 0 } tokenFile
            ? File.ReadAllText(tokenFile).Trim()
            : Environment.GetEnvironmentVariable(TokenVariable);
        var dryRun = args.Contains("--dry-run");
        if (string.IsNullOrWhiteSpace(token) && !dryRun)
        {
            throw new ArgumentException($"{TokenVariable} or {TokenFileVariable} must be set.");
        }

        var mergedAt = Environment.GetEnvironmentVariable("GIT_COMMIT_TIME") is { Length: > 0 } time ? DateTimeOffset.Parse(time) : (DateTimeOffset?)null;
        return new ApplierOptions(
            url,
            token ?? string.Empty,
            Value("--config-dir") ?? "config",
            Environment.GetEnvironmentVariable("GIT_COMMIT"),
            mergedAt,
            dryRun);
    }
}
