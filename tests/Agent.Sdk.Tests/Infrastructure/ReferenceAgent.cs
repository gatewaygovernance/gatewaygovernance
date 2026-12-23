using Agent.Sdk.Testing;

namespace Agent.Sdk.Tests.Infrastructure;

/// <summary>
/// The scaffold's reference agent under test, with its prompt published, one tool, <c>claim_status</c>, at the fake
/// MCP gateway, and its contract's handoff routes at the fake registry. The fake model has no default behaviour: each test scripts it.
/// </summary>
public sealed class ReferenceAgent : AgentTestHost<Program>
{
    /// <summary>Internal persona (pharmacy staff using the agent; routed to <c>pharmacy-support</c>).</summary>
    public const string Staff = "pharmacy_user";

    /// <summary>The persona that acknowledges and returns handoffs (never served).</summary>
    public const string Support = "handoff_staff";

    /// <summary>External persona (members); its route closes at a five-minute SLA and never sends the transcript.</summary>
    public const string Member = "member";

    /// <summary>The tool.</summary>
    public const string Tool = "claim_status";

    /// <summary>
    /// Creates the agent.
    /// </summary>
    public ReferenceAgent()
    {
        Prompts.Publish("claims-assistant", "v1", "You are the claims assistant.");
        Mcp.Tool(Tool, _ => ("""{"status":"paid"}""", false));
        Registry
            .Route(Staff, "pharmacy-support", "pharmacy-queue", ackMinutes: 30, transcriptAllowed: true)
            .Route(Member, "member-services", "member-services", ackMinutes: 5, fallback: "close");
    }
}
