using System.Net;
using LlmGateway.IntegrationTests.Infrastructure;
using Platform.Policy;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// ADR-0017 slice 4 end to end: budgets reserved atomically and settled with reported usage in PostgreSQL, the usage
/// ledger, threshold alerts, rate ceilings, and a store outage failing closed.
/// </summary>
public sealed class BudgetTests
{
    private const string Key = "mcpk_budget_0123456789";

    /// <summary>Calls settle on reported usage and are ledgered; a call whose worst case no longer fits is refused until the window resets.</summary>
    [Fact]
    public async Task TokenBudgets_SettleOnUsage_AndRefuseWhenFull()
    {
        using var gateway = Gateway(out var client, out var agent, [new PolicyBudgetDto(null, 1000, null, null)]);

        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, Chat(maxTokens: 900))).StatusCode);
        var refused = await client.SendAsync("/v1/chat/completions", Key, Chat(maxTokens: 990));

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("budget_exhausted", (await refused.JsonAsync())["error"]!["code"]!.GetValue<string>());
        Assert.NotNull(refused.Headers.RetryAfter);
        var ledger = await BudgetDatabase.LedgerAsync(gateway.BudgetSchema, agent.AgentId);
        Assert.Equal(2, ledger.Count);
        Assert.All(ledger, row => Assert.Equal((12L, 7L, 0.0001m), (row.Input, row.Output, row.Cost)));
        var audit = await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId && e.Decision == "allow");
        Assert.Equal((0.0001m, "USD"), (audit.Cost, audit.Currency));
        Assert.InRange(audit.BudgetUtilization!.Value, 0.01, 0.05);
        Assert.Equal("throttle", (await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId && e.Reason == "budget_exhausted")).Decision);
    }

    /// <summary>Concurrent calls cannot overrun a budget together: their worst cases are reserved atomically.</summary>
    [Fact]
    public async Task ConcurrentCalls_CannotOverrunABudget()
    {
        using var gateway = Gateway(out var client, out _, [new PolicyBudgetDto(null, 1000, null, null)]);
        gateway.Models.Delay = TimeSpan.FromMilliseconds(500);

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => client.SendAsync("/v1/chat/completions", Key, Chat(maxTokens: 600))));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.TooManyRequests], responses.Select(r => r.StatusCode).Order());
        Assert.Single(gateway.Models.Received);
    }

    /// <summary>A spend budget in a currency the binding does not price is refused; the gateway never converts.</summary>
    [Fact]
    public async Task SpendBudgets_RequireThePricedCurrency()
    {
        using var gateway = Gateway(out var client, out _, [new PolicyBudgetDto(null, null, 100m, "EUR")]);

        var response = await client.SendAsync("/v1/chat/completions", Key, Chat());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("budget_currency_unpriced", (await response.JsonAsync())["error"]!["code"]!.GetValue<string>());
    }

    /// <summary>Crossing 80 % of a persona's budget alerts the route for warn.</summary>
    [Fact]
    public async Task CrossingAThreshold_AlertsTheWarnRoute()
    {
        using var gateway = Gateway(out var client, out var agent, [new PolicyBudgetDto(LlmCallerPersona, 100, null, null)], escalation: [new PolicyEscalationRouteDto("warn", "finops", "pager:finops", 60)]);
        gateway.Models.Usage = (12, 70, 0);

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, Chat(maxTokens: 10))).StatusCode);

        var alert = Assert.Single(gateway.Alerts.Raised);
        Assert.Equal(("budget_80", "warn", "finops", agent.AgentId), (alert.Kind, alert.Severity, alert.Route!.Role, alert.AgentId));
    }

    /// <summary>rate-limits refuses calls over the agent's request ceiling with a Retry-After.</summary>
    [Fact]
    public async Task RateCeilings_Throttle()
    {
        using var gateway = Gateway(out var client, out _, controls: "controls:\n  rate-limits:\n    settings: { requestsPerMinute: 2 }\n");

        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, Chat())).StatusCode);
        var limited = await client.SendAsync("/v1/chat/completions", Key, Chat());

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("rate_limited", (await limited.JsonAsync())["error"]!["code"]!.GetValue<string>());
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    /// <summary>An unreachable budget store refuses the call in enforce.</summary>
    [Fact]
    public async Task UnreachableBudgetStore_FailsClosed()
    {
        using var gateway = Gateway(out var client, out _, [new PolicyBudgetDto(null, 1000, null, null)], overrides: new Dictionary<string, string?>
        {
            ["ConnectionStrings:Budgets"] = "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1",
        });

        var response = await client.SendAsync("/v1/chat/completions", Key, Chat());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("budget_unavailable", (await response.JsonAsync())["error"]!["code"]!.GetValue<string>());
        Assert.Empty(gateway.Models.Received);
    }

    /// <summary>An attempt that timed out may have run in full, so it is charged its worst case on top of what the answering binding reported.</summary>
    [Fact]
    public async Task TimedOutAttempts_AreChargedTheirWorstCase()
    {
        using var gateway = Gateway(out var client, out var agent, [new PolicyBudgetDto(null, 100_000, null, null)], overrides: new Dictionary<string, string?>
        {
            ["Bindings:0:Timeout"] = "00:00:00.300",
        });
        gateway.Models.Stalled[LlmGatewayFactory.PrimaryEndpoint] = true;

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, Chat(maxTokens: 100))).StatusCode);

        var row = Assert.Single(await BudgetDatabase.LedgerAsync(gateway.BudgetSchema, agent.AgentId));
        Assert.Equal((InputEstimate + 12L, 100L + 7L), (row.Input, row.Output));
    }

    /// <summary>An answer without usage is charged its worst case, not its input alone.</summary>
    [Fact]
    public async Task AnswersWithoutUsage_AreChargedTheirWorstCase()
    {
        using var gateway = Gateway(out var client, out var agent, [new PolicyBudgetDto(null, 100_000, null, null)]);
        gateway.Models.OmitUsage = true;

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, Chat(maxTokens: 100))).StatusCode);

        var row = Assert.Single(await BudgetDatabase.LedgerAsync(gateway.BudgetSchema, agent.AgentId));
        Assert.Equal((InputEstimate, 100L), (row.Input, row.Output));
    }

    /// <summary>Resolved question 3: when the contract budgets by persona, a call without a subject token needs a system budget or grant.</summary>
    [Fact]
    public async Task SystemCalls_NeedASystemGrantOrBudget()
    {
        using (var gateway = Gateway(out var client, out _, [new PolicyBudgetDto("clinician", 1000, null, null)]))
        {
            var refused = await client.SendAsync("/v1/chat/completions", Key, Chat());
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("system_persona_not_granted", (await refused.JsonAsync())["error"]!["code"]!.GetValue<string>());
            Assert.Empty(gateway.Models.Received);
        }

        using (var gateway = Gateway(out var client, out _, [new PolicyBudgetDto("clinician", 1000, null, null), new PolicyBudgetDto(LlmCallerPersona, 1000, null, null)]))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, Chat())).StatusCode);
        }
    }

    /// <summary>The persona of calls without a subject token.</summary>
    private const string LlmCallerPersona = "system";

    /// <summary>Estimated input tokens of <see cref="Chat"/>: its 41 characters at four per token, plus one.</summary>
    private const long InputEstimate = 11;

    /// <summary>
    /// A chat body with an output limit.
    /// </summary>
    private static System.Text.Json.Nodes.JsonObject Chat(int? maxTokens = null)
    {
        var body = LlmTestAgents.Chat(content: "Summarise claim C-1.");
        if (maxTokens is { } max) body["max_tokens"] = max;
        return body;
    }

    /// <summary>
    /// A gateway with one registered agent and its budgets.
    /// </summary>
    private static LlmGatewayFactory Gateway(
        out HttpClient client,
        out EffectivePolicyDto agent,
        IReadOnlyList<PolicyBudgetDto>? budgets = null,
        IReadOnlyList<PolicyEscalationRouteDto>? escalation = null,
        string? controls = null,
        Dictionary<string, string?>? overrides = null)
    {
        var gateway = new LlmGatewayFactory(overrides, controls);
        agent = LlmTestAgents.Agent("spn-budget", budgets: budgets) with { Escalation = escalation };
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        client = gateway.CreateClient();
        return gateway;
    }
}
