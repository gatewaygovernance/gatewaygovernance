# Agent Migration Playbook

Moves an existing agent from calling MCP servers directly to calling them through the MCP gateway (plan Phase 7,
MG-A01, MG-A02). The change is **client-side only**. The agent's tools, prompts and business logic stay the same, and
so do the MCP servers' tool code and connectors.

`MigrationTests` proves this for both client stacks in use: the official MCP SDK client, and hand-rolled JSON-RPC over
HTTP. In each case the same agent code returns the same tool result directly and through the gateway. Only the endpoint
changes, plus one added header.

## 1. What changes in the agent

| Setting | Before (direct) | After (gateway) |
|---|---|---|
| MCP endpoint | `https://claims-mcp.internal/mcp` (one per server) | `https://mcp-gateway.example.com/mcp` (one for all servers) |
| `Authorization` | Agent token for the server's audience | Agent token for the gateway's audience (`api://mcp-gateway/.default`) |
| `X-Subject-Token` | — | The signed-in user's access token, unchanged |
| Tool names | As each server exposes them | The same. If two servers expose the same name, both are prefixed `<server-key>__` (see ADR-0007) |
| Prompts and resources | Read from each server | Read through the gateway: only registered, granted prompts and resources are listed and readable (see ADR-0010). Resource URIs are unchanged |

Nothing else changes. The gateway speaks MCP `2026-07-28` (stateless, the default of current SDKs) as well as
`2025-11-25` and `2025-06-18` (sessions), whatever a server speaks, so the SDK negotiates as before.

**Agents on 2026-07-28** have one extra rule: list tools before calling them. A tool parameter annotated
`x-mcp-header` must be mirrored into an `Mcp-Param-*` header, and the client learns this from the tool definition;
standard SDK clients do it automatically. Input requests (elicitation) work through the gateway in form mode for agents
that declare the capability (ADR-0009).

### Token acquisition

- **Agent token.** The agent's existing workload identity requests a token for the gateway scope instead of the
  server's scope. No new secret is needed. With `DefaultAzureCredential`, only the scope string changes.
- **Subject token.** The agent forwards the token it already holds for the user it acts for: the user's access token
  from the agent's own sign-in flow, sent unchanged in `X-Subject-Token`. Agents must not mint, cache across users, or
  alter it. The gateway validates it (issuer, audience, expiry, signature) and maps the user's persona from it.
- **Several users.** Open one MCP session per user. The gateway binds each session to the agent and environment
  (session-binding), and every call carries the subject token of the user it is for.

The reference agent in `templates/agent`, built on the Agent SDK ([ADR-0021](../adr/0021-agent-sdk.md)), is the
reference implementation: its `McpGatewayClient` does all of the above. New agents start from it; existing agents
adopt it through their migration (AR-O03).

### What does not change on the server side

Servers are onboarded to the gateway once, when they are registered (Phase 0B/5), not per agent. Onboarding covers:

- an mTLS listener that trusts the gateway's client certificate;
- for `token-exchange` servers, acceptance of gateway-exchanged tokens and of `X-Agent-Principal` on that listener
  only (ADR-0002).

An agent migration never waits on server code.

## 2. Prerequisites (checked before a wave starts)

1. **Registration.** The agent is registered and `active`, with an attested workload identity, an environment
   principal that matches its token's `sub`, and a sponsor.
2. **Contract.** An approved access contract grants every tool the agent uses, for each persona it serves. Use the
   registry's catalog to list the tools the agent calls today.
3. **Servers.** Every server the agent uses is registered and attested, and onboarded to the gateway (mTLS listener).
4. **Monitoring.** The agent's sponsor is subscribed to sponsor alerts (denials, rate breaches, suspensions).

## 3. Steps per agent

| Step | Who | What |
|---|---|---|
| 1 | Agent team | Optional for pilots and complex agents: ask for a shadow period, `shadowUntil` on the contract, at most 14 days after it takes effect. It goes through the normal review and approval workflow. |
| 2 | Agent team | Change the endpoint, token scope and `X-Subject-Token` (section 1). Add the guardrail workflow from `templates/agent/.github/workflows/mcp-guardrail.yml`. |
| 3 | Agent team | Deploy to staging and run the agent's own regression suite. |
| 4 | Platform | Check `MigrationStatus()` for the agent: `migrated`, or `shadow` with its would-be denials. |
| 5 | Agent team + reviewer | During a shadow period, review every `shadow:` audit event. Fix the contract (new version through the workflow) or the agent until there are none. |
| 6 | Agent team | Deploy to production. With a shadow period, cut-over happens automatically when `shadowUntil` passes. |
| 7 | Platform | Confirm zero unexpected denies for 48 hours. Rollback is the reverse of step 2; the direct path stays open until step 8. |
| 8 | Platform | Once `ServerIsolationReadiness()` shows a server ready, set `isolate: true` for it in the wave tracker. ArgoCD then applies the gateway-only network policy (MG-01, section 5). |

## 4. Shadow mode

Shadow mode lets a pilot agent run through the gateway while its contract is tuned, without breaking it.

**It is off by default.** It works only where the platform sets `Gateway:AllowShadowMode=true` (pilot environments
during migration waves) and only while the agent's approved contract has a `shadowUntil` in the future. The registry
caps the period at 14 days. `shadowUntil` is part of the reviewed contract and immutable once submitted.

| Recorded instead of enforced | Always enforced |
|---|---|
| Tool not granted by the contract (an attested catalog tool on a server the agent's policy includes) | Agent and subject identity, session binding, protocol |
| Rate ceilings (agent and per tool), except while an operator has throttled the agent (EP-01) | Agent lifecycle and EP-01 enforcement (throttle, suspend, deny, global deny) |
| | Tool attestation, manifest pinning and schema validation |
| | Response inspection (sensitive-data leaks, prompt injection) |
| | Audit, including fail-closed |

Every request that would have been refused is audited with decision `allow` and reason `shadow:<reasons>`, for example
`shadow:not_granted` or `shadow:rate_limited`. It is forwarded to the SIEM as a security-relevant event.
`MigrationStatus()` counts these per agent.

## 5. Closing the direct path (MG-01)

When every agent that uses a server has migrated, direct access to it is closed. Run `ServerIsolationReadiness()`;
`ReadyToIsolate` must be true. Then:

- **Kubernetes servers.** Set `isolate: true` in the server's file in the configuration repository
  (`migration/servers/<server-key>.yaml`, with `serverKey`, `namespace` and `ports`). The `mcp-server-isolation`
  ApplicationSet installs `deploy/helm/mcp-server-isolation` into the server's namespace. The policy admits ingress only
  from the gateway pods, plus listed operational peers such as metrics scraping, which are never agents. The ArgoCD
  project for this rollout can only create NetworkPolicies in `mcp-srv-*` namespaces. The chart selects the gateway
  pods by the label the platform-service chart gives them, `app.kubernetes.io/name: mcp-gateway`; a selector that
  matches no pod would cut the gateway off too, so check one gateway call per server after the policy lands.
- **Servers outside Kubernetes** (App Service, VMs, SaaS):
  - Require mTLS with the gateway's client certificate on the MCP listener and reject every other client certificate.
    This is already true after onboarding; closing the path means removing any non-mTLS listener.
  - Expose the server only through a private endpoint reachable from the gateway subnet. Remove public network access.
  - Where the platform supports it, restrict the server's inbound access to the gateway's egress address range.
  - For SaaS servers that support neither: an IP allowlist of the gateway's egress addresses, plus a token audience
    that only the gateway can obtain. Record the residual risk in the risk register.
- **Verification.** From an agent's namespace or subnet, a direct connection attempt to the server must fail. From the
  gateway it must succeed. Record both in the wave evidence.

New servers are registered with `isolate: true` from the start: they are never reachable directly.

## 6. Keeping new agents on the gateway

New agents start from `templates/agent`, which points at the gateway and includes the guardrail workflow. The
guardrail is `build/check_agent_endpoints.py`, run in CI through the reusable `agent-endpoint-guardrail` workflow. It
fails the build when code or configuration contains a URL that either:

- has the host of a registered MCP server (read from `config/servers` in the configuration repository), or
- looks like an MCP endpoint (`/mcp`, `/sse`) on a host other than the gateway.

A reviewed exception, such as a contract-test fixture, is marked on its line with `mcp-endpoint-allow: <reason>`.
Network policy remains the enforcement; the guardrail catches the mistake before it is deployed.

## 7. Wave plan and tracking

- **Waves.** Waves follow business themes (plan 7.3). Each wave lists its agents and the servers they use. A wave is
  complete when every agent in it shows `migrated` in `MigrationStatus()` and the servers no other agent depends on
  are isolated.
- **Tracker.** The tracker is the `Migration` folder of KQL functions in the audit database
  (`deploy/azure/audit/governance.kql`), next to the governance view:
  - `MigrationStatus(lookbackDays)`: active agents with gateway calls, would-be denials and status (`not-migrated`, `shadow`,
    `migrated`).
  - `ServerIsolationReadiness(lookbackDays)`: per server, the agents still pending and whether direct access can be closed.
- **Pilot exit criterion.** Two agents run in production through the gateway with zero unexpected denies at cut-over
  (plan 7.2).
