using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Identity;
using Platform.Security.Hashing;
using Platform.Security.Manifests;

namespace Gateway.Policy.Approval;

/// <summary>
/// The person's approval of one tool call (write-approval, ADR-0012 decision 6). An agent can answer a prompt in its own client,
/// so an approval is proven by a token from the person's own identity provider: a subject token whose RFC 9396
/// <c>authorization_details</c> names this server, tool and argument digest. The client obtains it by step-up or CIBA
/// with the details the gateway's refusal lists, and presents it in <see cref="Header"/>.
/// </summary>
public static class ToolCallApproval
{
    /// <summary>Header carrying the approval token.</summary>
    public const string Header = "X-Approval-Token";

    /// <summary>RFC 9396 claim carrying the approved actions.</summary>
    public const string AuthorizationDetailsClaim = "authorization_details";

    /// <summary>Authorization details type of a tool call approval.</summary>
    public const string Type = "mcp_tool_call";

    /// <summary>
    /// Returns the authorization details entry that approves this call.
    /// </summary>
    /// <param name="serverKey">Server key.</param>
    /// <param name="tool">Tool name as the agent sees it.</param>
    /// <param name="arguments">Call arguments.</param>
    /// <returns>The entry: type, server, tool and <c>arguments_digest</c>.</returns>
    public static JsonObject Required(string serverKey, string tool, JsonNode? arguments) => new()
    {
        ["type"] = Type,
        ["server"] = serverKey,
        ["tool"] = tool,
        ["arguments_digest"] = Digest(arguments),
    };

    /// <summary>
    /// Digest of call arguments: <c>sha256:</c> and the hex SHA-256 of their canonical JSON (object keys sorted by
    /// ordinal, no insignificant whitespace; no arguments count as <c>{}</c>).
    /// </summary>
    /// <param name="arguments">Call arguments.</param>
    /// <returns>The digest.</returns>
    public static string Digest(JsonNode? arguments) => "sha256:" + Sha256Hex.Of(CanonicalJson.Canonicalize(arguments ?? new JsonObject()));

    /// <summary>
    /// Returns whether a validated approval token carries the required entry.
    /// </summary>
    /// <param name="approval">Validated approval token.</param>
    /// <param name="required">Entry from <see cref="Required"/>.</param>
    /// <returns><c>true</c> when an entry matches on every field.</returns>
    public static bool Covers(ValidatedIdentity approval, JsonObject required) =>
        Entries(approval).Any(entry => required.All(field => entry[field.Key] is JsonValue value && value.TryGetValue<string>(out var text) && text == field.Value!.GetValue<string>()));

    /// <summary>
    /// Reads the token's authorization details entries, whether the claim was mapped as one array or one entry per claim.
    /// </summary>
    private static IEnumerable<JsonObject> Entries(ValidatedIdentity approval)
    {
        var raw = approval.Claims.GetValueOrDefault(AuthorizationDetailsClaim) switch
        {
            string single => [single],
            string[] many => many,
            _ => [],
        };
        foreach (var text in raw)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                continue;
            }

            foreach (var entry in node is JsonArray array ? array.OfType<JsonObject>() : node is JsonObject single ? [single] : []) yield return entry;
        }
    }
}
