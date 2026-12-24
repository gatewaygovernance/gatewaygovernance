using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.Policy.Approval;
using Gateway.TestSupport;
using Platform.Policy;

namespace Gateway.IntegrationTests;

/// <summary>
/// ADR-0012 decision 6: a tier can require the person's approval of every call to a writing tool (write-approval) and limit how
/// long a session, or the person's authentication, lasts (session-limit).
/// </summary>
public sealed class TierRequirementTests : GatewayTestBase
{
    private static readonly JsonObject Arguments = new() { ["claimId"] = "C12345678" };

    /// <summary>
    /// A write without approval is refused with the details to obtain; an approval for the exact call works once, and
    /// an approval for other arguments does not.
    /// </summary>
    [Fact]
    public async Task WritingTool_NeedsSingleUseApprovalOfTheExactCall()
    {
        Gateway.Policies.Set(Policy("spn-approval", approval: true));
        var client = Gateway.Agent("spn-approval");
        await client.InitializeAsync();

        var unapproved = await client.CallToolAsync("claims_lookup", Arguments.DeepClone().AsObject());
        Assert.Equal(HttpStatusCode.Forbidden, unapproved.Status);
        Assert.Equal("human_approval_required", unapproved.Reason);
        var details = unapproved.Body!["error"]!["data"]!["authorizationDetails"]![0]!;
        Assert.Equal((ToolCallApproval.Type, TestPolicies.ServerKey, "claims_lookup", ToolCallApproval.Digest(Arguments)),
            (details["type"]!.GetValue<string>(), details["server"]!.GetValue<string>(), details["tool"]!.GetValue<string>(), details["arguments_digest"]!.GetValue<string>()));

        client.Headers[ToolCallApproval.Header] = Approval(new JsonObject { ["claimId"] = "C99999999" });
        Assert.Equal("human_approval_required", (await client.CallToolAsync("claims_lookup", Arguments.DeepClone().AsObject())).Reason);

        client.Headers[ToolCallApproval.Header] = Approval(Arguments);
        var approved = await client.CallToolAsync("claims_lookup", Arguments.DeepClone().AsObject());
        var replayed = await client.CallToolAsync("claims_lookup", Arguments.DeepClone().AsObject());

        Assert.Equal(HttpStatusCode.OK, approved.Status);
        Assert.Null(approved.Reason);
        Assert.Equal("human_approval_required", replayed.Reason);
    }

    /// <summary>A tool that declares it only reads needs no approval.</summary>
    [Fact]
    public async Task ReadOnlyTool_NeedsNoApproval()
    {
        var policy = Policy("spn-approval-read", approval: true);
        var server = policy.Servers[0];
        policy = policy with { Servers = [server with { Tools = [.. server.Tools.Select(t => t.Name == "claims_lookup" ? t with { Writes = false } : t)] }] };
        Gateway.Policies.Set(policy);
        var client = Gateway.Agent("spn-approval-read");
        await client.InitializeAsync();

        var reply = await client.CallToolAsync("claims_lookup", Arguments.DeepClone().AsObject());

        Assert.Equal(HttpStatusCode.OK, reply.Status);
    }

    /// <summary>A person who authenticated longer ago than the tier allows is refused.</summary>
    [Fact]
    public async Task StaleAuthentication_IsRefused()
    {
        Gateway.Policies.Set(Policy("spn-session-limit", maxSessionMinutes: 30));
        var authTime = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds();
        var stale = new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token("spn-session-limit"),
            Gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona, ["auth_time"] = authTime }));

        var refused = await stale.InitializeAsync();
        var fresh = await Gateway.Agent("spn-session-limit").InitializeAsync();

        Assert.Equal("session_limit_exceeded", refused.Reason);
        Assert.Equal(HttpStatusCode.OK, fresh.Status);
    }

    /// <summary>
    /// A claims agent whose tier sets the given requirements.
    /// </summary>
    private static EffectivePolicyDto Policy(string principal, bool approval = false, int? maxSessionMinutes = null) =>
        TestPolicies.ClaimsAgent(principal) with { RiskTier = 3, TierRequirements = new PolicyTierRequirementsDto(approval, maxSessionMinutes) };

    /// <summary>
    /// An approval token from the person's identity provider for a call to <c>claims_lookup</c> with the arguments.
    /// </summary>
    private string Approval(JsonObject arguments) => Gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object>
    {
        ["persona"] = TestPolicies.Persona,
        ["jti"] = Guid.NewGuid().ToString("N"),
        [ToolCallApproval.AuthorizationDetailsClaim] = new[]
        {
            new Dictionary<string, object>
            {
                ["type"] = ToolCallApproval.Type,
                ["server"] = TestPolicies.ServerKey,
                ["tool"] = "claims_lookup",
                ["arguments_digest"] = ToolCallApproval.Digest(arguments),
            },
        },
    });
}
