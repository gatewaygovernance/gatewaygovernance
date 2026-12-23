namespace Agent.Sdk.Gateways;

/// <summary>
/// The error-contract classes both gateways use (docs/api/error-contract.md), which decide how the agent reacts.
/// </summary>
public static class RefusalClasses
{
    /// <summary>Do not retry: identity, grant, lifecycle or enforcement.</summary>
    public const string Authorization = "authorization";

    /// <summary>Do not retry unchanged: the request or its content is not acceptable.</summary>
    public const string Validation = "validation";

    /// <summary>A gateway or a dependency failed; the resilience policies have already retried.</summary>
    public const string Upstream = "upstream";

    /// <summary>A ceiling or budget was reached.</summary>
    public const string RateLimit = "rate_limit";
}

/// <summary>
/// A refusal from a gateway, read from its structured error (AR-F04 structured denial handling): the reason and class
/// come from the gateway, never from parsing message text.
/// </summary>
public sealed class GatewayRefusal : Exception
{
    /// <summary>
    /// Creates a refusal.
    /// </summary>
    /// <param name="gateway">Which gateway refused (<c>llm-gateway</c> or <c>mcp-gateway</c>).</param>
    /// <param name="reason">Machine-readable reason.</param>
    /// <param name="refusalClass">Error-contract class.</param>
    /// <param name="message">Gateway message.</param>
    /// <param name="retryAfter">Delay the gateway advised, if any.</param>
    public GatewayRefusal(string gateway, string reason, string refusalClass, string message, TimeSpan? retryAfter = null)
        : base(message)
    {
        Gateway = gateway;
        Reason = reason;
        Class = refusalClass;
        RetryAfter = retryAfter;
    }

    /// <summary>Which gateway refused.</summary>
    public string Gateway { get; }

    /// <summary>Machine-readable reason.</summary>
    public string Reason { get; }

    /// <summary>Error-contract class.</summary>
    public string Class { get; }

    /// <summary>Delay the gateway advised.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>
    /// Whether the refusal means the agent may not act at all any more (next-call deny, EP-01): the turn stops and
    /// nothing is retried.
    /// </summary>
    public bool AgentBarred => Reason is "agent_denied" or "agent_suspended" or "deny_all" or "agent_not_active" or "identity_not_active" or "agent_not_registered";

    /// <summary>
    /// Whether the guardrail withheld content (a guardrail block or a regulated-data event, AR-F11).
    /// </summary>
    public bool GuardrailBlock => Reason is "content_unsafe" or "completion_blocked" or "prompt_blocked" or "inspection_blocked";

    /// <summary>
    /// Classifies a refusal without a class from its HTTP status.
    /// </summary>
    /// <param name="status">HTTP status.</param>
    /// <returns>The class.</returns>
    public static string ClassOf(int status) => status switch
    {
        401 or 403 => RefusalClasses.Authorization,
        429 => RefusalClasses.RateLimit,
        >= 500 => RefusalClasses.Upstream,
        _ => RefusalClasses.Validation,
    };
}
