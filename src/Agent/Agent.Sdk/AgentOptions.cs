namespace Agent.Sdk;

/// <summary>
/// Who the agent is and the two gateways it may use, bound from <c>Agent</c> (ADR-0021). There is no setting for a model
/// provider or a domain system: the model client targets only the LLM gateway and the tool client only the MCP gateway
/// (AR-F03).
/// </summary>
public sealed class AgentOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Agent";

    /// <summary>Registry key of the agent.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Agent version (semantic).</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Deployment environment.</summary>
    public string Environment { get; set; } = "prod";

    /// <summary>Audience of the tokens callers present to the agent's API (the person's token).</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Model catalog key requested from the LLM gateway.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Name of the system prompt in the prompt store (AR-I02).</summary>
    public string SystemPrompt { get; set; } = string.Empty;

    /// <summary>Prompt-store label resolved at run time (e.g. <c>current</c>); the store decides the version.</summary>
    public string PromptLabel { get; set; } = "current";

    /// <summary>The LLM gateway.</summary>
    public GatewayEndpoint LlmGateway { get; set; } = new();

    /// <summary>The MCP gateway.</summary>
    public GatewayEndpoint McpGateway { get; set; } = new();

    /// <summary>Header carrying the person's token to both gateways.</summary>
    public string SubjectTokenHeader { get; set; } = "X-Subject-Token";

    /// <summary>Header declaring the prompt version to the LLM gateway (AU-02).</summary>
    public string PromptVersionHeader { get; set; } = "X-Prompt-Version";

    /// <summary>Loop bounds (AR-F07).</summary>
    public TurnBounds Bounds { get; set; } = new();

    /// <summary>Conversation state (AR-F06).</summary>
    public ConversationOptions Conversation { get; set; } = new();

    /// <summary>
    /// Whether turn results carry the trajectory (tool calls with their arguments, handoffs, refusals) for the
    /// evaluation harness (EV-F05). Only in a non-production environment: startup refuses it in <c>prod</c>.
    /// </summary>
    public bool ExposeTrajectory { get; set; }

    /// <summary>
    /// Checks the options. An invalid agent does not start.
    /// </summary>
    /// <param name="isDevelopment">Whether the host runs in the Development environment.</param>
    /// <exception cref="InvalidOperationException">On a missing or unsafe setting.</exception>
    public void Validate(bool isDevelopment)
    {
        foreach (var (value, name) in new[] { (Key, nameof(Key)), (Name, nameof(Name)), (Audience, nameof(Audience)), (Model, nameof(Model)), (SystemPrompt, nameof(SystemPrompt)) })
        {
            if (string.IsNullOrWhiteSpace(value)) throw Invalid($"{name} is required");
        }

        LlmGateway.Validate(nameof(LlmGateway), isDevelopment);
        McpGateway.Validate(nameof(McpGateway), isDevelopment);
        Bounds.Validate();
        Conversation.Validate(isDevelopment);
        if (ExposeTrajectory && string.Equals(Environment, "prod", StringComparison.OrdinalIgnoreCase)) throw Invalid("ExposeTrajectory is for the evaluation environment only, never prod");
    }

    /// <summary>
    /// Creates a configuration error.
    /// </summary>
    internal static InvalidOperationException Invalid(string problem) => new($"{SectionName}: {problem}.");
}

/// <summary>
/// One gateway: where it is and the scope of the agent's workload token for it.
/// </summary>
public sealed class GatewayEndpoint
{
    /// <summary>Base URL (HTTPS).</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>Scope requested for the agent's token (e.g. <c>api://llm-gateway/.default</c>).</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>
    /// Checks the endpoint.
    /// </summary>
    /// <param name="name">Setting name, for messages.</param>
    /// <param name="isDevelopment">Whether plain HTTP is tolerated (Development only).</param>
    /// <exception cref="InvalidOperationException">When the endpoint or scope is missing, or not HTTPS outside Development.</exception>
    public void Validate(string name, bool isDevelopment)
    {
        if (Endpoint is null || !Endpoint.IsAbsoluteUri) throw AgentOptions.Invalid($"{name}:Endpoint must be an absolute URL");
        if (Endpoint.Scheme != Uri.UriSchemeHttps && !isDevelopment) throw AgentOptions.Invalid($"{name}:Endpoint must use HTTPS");
        if (string.IsNullOrWhiteSpace(Scope)) throw AgentOptions.Invalid($"{name}:Scope is required");
    }
}

/// <summary>
/// Bounds on one turn (AR-F07). Exceeding one stops the turn with a structured result, a span attribute and a handoff.
/// Platform defaults apply when unset; the ceilings cannot be raised by an agent.
/// </summary>
public sealed class TurnBounds
{
    /// <summary>Highest allowed <see cref="MaxToolIterations"/>.</summary>
    public const int ToolIterationCeiling = 32;

    /// <summary>Longest allowed <see cref="Timeout"/>.</summary>
    public static readonly TimeSpan TimeoutCeiling = TimeSpan.FromMinutes(5);

    /// <summary>Model calls that may request tools in one turn.</summary>
    public int MaxToolIterations { get; set; } = 8;

    /// <summary>Wall-clock limit of one turn.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Model tokens (input plus output) one turn may use.</summary>
    public long MaxTokens { get; set; } = 32_000;

    /// <summary>Consecutive failed tool calls after which the turn is handed to a person (AR-F11).</summary>
    public int MaxConsecutiveToolFailures { get; set; } = 2;

    /// <summary>
    /// Checks the bounds.
    /// </summary>
    /// <exception cref="InvalidOperationException">When a bound is not positive or exceeds its ceiling.</exception>
    public void Validate()
    {
        if (MaxToolIterations is < 1 or > ToolIterationCeiling) throw AgentOptions.Invalid($"Bounds:MaxToolIterations must be 1 to {ToolIterationCeiling}");
        if (Timeout <= TimeSpan.Zero || Timeout > TimeoutCeiling) throw AgentOptions.Invalid($"Bounds:Timeout must be positive and at most {TimeoutCeiling}");
        if (MaxTokens <= 0) throw AgentOptions.Invalid("Bounds:MaxTokens must be positive");
        if (MaxConsecutiveToolFailures < 1) throw AgentOptions.Invalid("Bounds:MaxConsecutiveToolFailures must be at least 1");
    }
}

/// <summary>
/// Conversation state (AR-F06, AR-05): encrypted at rest with a key from the secret store, scoped per agent and person,
/// expiring with the session, deletable on request, and audited on every read and write.
/// </summary>
public sealed class ConversationOptions
{
    /// <summary>Longest allowed <see cref="Ttl"/>: nothing outlives a working day without a contract that names it.</summary>
    public static readonly TimeSpan TtlCeiling = TimeSpan.FromHours(24);

    /// <summary>How long a conversation is kept after its last turn.</summary>
    public TimeSpan Ttl { get; set; } = TimeSpan.FromHours(8);

    /// <summary>AES-256 key (base64, 32 bytes) from the secret store. Required outside Development.</summary>
    public string? EncryptionKey { get; set; }

    /// <summary>Messages kept per conversation (oldest dropped first).</summary>
    public int MaxMessages { get; set; } = 50;

    /// <summary>
    /// Checks the settings.
    /// </summary>
    /// <param name="isDevelopment">Whether a generated key is tolerated (Development only).</param>
    /// <exception cref="InvalidOperationException">When the key is missing or malformed, or the TTL is out of range.</exception>
    public void Validate(bool isDevelopment)
    {
        if (Ttl <= TimeSpan.Zero || Ttl > TtlCeiling) throw AgentOptions.Invalid($"Conversation:Ttl must be positive and at most {TtlCeiling}");
        if (MaxMessages < 2) throw AgentOptions.Invalid("Conversation:MaxMessages must be at least 2");
        if (EncryptionKey is null)
        {
            if (!isDevelopment) throw AgentOptions.Invalid("Conversation:EncryptionKey is required (mount it from the secret store)");
            return;
        }

        if (Key() is not { Length: 32 }) throw AgentOptions.Invalid("Conversation:EncryptionKey must be 32 bytes, base64");
    }

    /// <summary>
    /// Decodes the key.
    /// </summary>
    /// <returns>The key bytes, or <c>null</c> when none is set or it is not base64.</returns>
    public byte[]? Key()
    {
        if (EncryptionKey is null) return null;
        try
        {
            return Convert.FromBase64String(EncryptionKey);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
