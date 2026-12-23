using System.ComponentModel;
using McpServer.Sdk.Governance;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ClaimsStatusConnector.Context;

/// <summary>
/// A reviewed prompt (MS-F05). Its arguments are checked against a closed list before they reach the text, so a prompt
/// can never carry injected instructions; the gateway inspects the rendered prompt as well.
/// </summary>
[McpServerPromptType]
public sealed class ClaimPrompts
{
    /// <summary>
    /// Asks the model to explain a claim status to the persona in plain language.
    /// </summary>
    /// <param name="status">Status code.</param>
    /// <returns>The prompt text.</returns>
    /// <exception cref="McpException">When the status is not a known code.</exception>
    [McpServerPrompt(Name = "explain_claim_status")]
    [Description("Explains a claim status code in plain language for the person asking.")]
    [ContextGovernance(["claims"], "claims.read", callsPerMinute: 30)]
    public static string Explain([Description("Claim status code, for example paid or denied.")] string status) =>
        ClaimReference.Codes.TryGetValue(status, out var meaning)
            ? $"Explain to the person, in two plain sentences and without guessing at reasons not on the claim, what the claim status '{status}' means: {meaning}"
            : throw new McpException("Unknown status code.");
}
