namespace LlmGateway.Pipeline;

/// <summary>
/// Gateway settings (<c>LlmGateway</c> section).
/// </summary>
public sealed class LlmGatewayOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "LlmGateway";

    /// <summary>Production environment name.</summary>
    public const string Production = "prod";

    /// <summary>Deployment environment (<c>prod</c>, <c>staging</c>, <c>dev</c>); agents must be registered for it.</summary>
    public string Environment { get; set; } = Production;

    /// <summary>Header carrying the optional subject token (the MCP gateway's header, so agents send one name).</summary>
    public string SubjectTokenHeader { get; set; } = "X-Subject-Token";

    /// <summary>Header carrying the agent's prompt version id (OB-F02), recorded on the span and the audit event.</summary>
    public string PromptVersionHeader { get; set; } = "X-Prompt-Version";

    /// <summary>Largest request body accepted, in bytes.</summary>
    public long MaxRequestBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Most messages a chat request may carry.</summary>
    public int MaxMessages { get; set; } = 1024;

    /// <summary>Development escape: accept <c>http</c> provider endpoints (a local model server). Refused in <c>prod</c>.</summary>
    public bool AllowInsecureBackends { get; set; }

    /// <summary>
    /// Checks the settings agree.
    /// </summary>
    /// <exception cref="InvalidOperationException">When an insecure setting is used in production.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Environment)) throw new InvalidOperationException($"{SectionName}:{nameof(Environment)} is required.");
        if (AllowInsecureBackends && IsProduction) throw new InvalidOperationException($"{SectionName}:{nameof(AllowInsecureBackends)} is refused in '{Production}'.");
        if (MaxRequestBytes < 1024 || MaxMessages < 1) throw new InvalidOperationException($"{SectionName}: request limits must be positive.");
    }

    /// <summary>Whether this is the production environment.</summary>
    public bool IsProduction => string.Equals(Environment, Production, StringComparison.OrdinalIgnoreCase);
}
