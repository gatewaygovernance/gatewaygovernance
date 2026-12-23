using System.ComponentModel;
using System.Text.Json;
using McpServer.Sdk.Governance;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ClaimsStatusConnector.Context;

/// <summary>
/// Read-only reference context (MS-F05): the claim status codes, as one document and one code at a time. Resources
/// carry reference data, never a person's data; anything about a member is a tool, where the SDK projects and
/// de-identifies it.
/// </summary>
[McpServerResourceType]
public sealed class ClaimReference
{
    /// <summary>Status codes and what they mean.</summary>
    public static readonly IReadOnlyDictionary<string, string> Codes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["paid"] = "The claim was adjudicated and paid.",
        ["denied"] = "The claim was adjudicated and not paid; the reason is on the claim.",
        ["pending"] = "The claim is waiting for adjudication.",
        ["reversed"] = "A paid claim was reversed by the pharmacy.",
    };

    /// <summary>
    /// Every status code.
    /// </summary>
    /// <returns>The codes as JSON.</returns>
    [McpServerResource(UriTemplate = "claims://reference/status-codes", Name = "claim_status_codes", MimeType = "application/json")]
    [Description("The claim status codes and what each means.")]
    [ContextGovernance(["claims"], "claims.read", callsPerMinute: 60)]
    public static string All() => JsonSerializer.Serialize(Codes);

    /// <summary>
    /// One status code.
    /// </summary>
    /// <param name="code">Status code.</param>
    /// <returns>The code's meaning as JSON.</returns>
    /// <exception cref="McpException">When the code is unknown.</exception>
    [McpServerResource(UriTemplate = "claims://reference/status-codes/{code}", Name = "claim_status_code", MimeType = "application/json")]
    [Description("What one claim status code means.")]
    [ContextGovernance(["claims"], "claims.read", callsPerMinute: 60)]
    public static string One(string code) =>
        Codes.TryGetValue(code, out var meaning)
            ? JsonSerializer.Serialize(new { code, meaning })
            : throw new McpException("Unknown status code.");
}
