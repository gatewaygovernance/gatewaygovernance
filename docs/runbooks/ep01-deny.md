# Denying or Suspending an Agent (EP-01) and Global Deny-All

**Signal.** One of:

- A security incident needs an agent stopped now.
- An `EnforcementDenyActivated` alert (someone did it; confirm it was intended).

**Impact.** A denied or suspended agent is refused on its next call, on every replica, regardless of tokens or contracts. Global deny-all refuses every agent.

## Act

Use the gateway admin API: operations network, MFA admin token (activate the `Gateway.Admin` role in PIM first).

| Action | Request |
|---|---|
| Deny an agent (until lifted) | `PUT /admin/v1/enforcement/agents/{agentId}` with `{"level":"Denied","reason":"INC-1234"}` |
| Suspend temporarily | `PUT /admin/v1/enforcement/agents/{agentId}` with `{"level":"Suspended","reason":"INC-1234","expiresAt":"<UTC>"}` |
| Throttle (reduced ceilings) | `PUT /admin/v1/enforcement/agents/{agentId}` with `{"level":"Throttled","reason":"..."}` |
| Lift | `DELETE /admin/v1/enforcement/agents/{agentId}` |
| Global deny-all | `PUT /admin/v1/enforcement/global` with `{"denyAll":true,"reason":"INC-1234"}`; lift with `"denyAll":false` |

The agent id is in the registry (`GET /v1/agents?externalKey=...`) or in any audit event for the agent.

Every change is:

- published on `enforcement-changed`
- mirrored into the registry's audited enforcement records (`GET /v1/enforcement-records?agentId=...`)
- forwarded to the SIEM

Exchanged tokens cached for the agent are evicted on the replica that refuses its next call.

For a permanent decision, also change the agent in the registry: suspend it (`POST /v1/agents/{id}/transitions` to `Suspended`) or retire it (`POST /v1/agents/{id}/retirement`, see [agent-lifecycle.md](agent-lifecycle.md)). This removes its grants at the source.

## Verify

- The agent's next call is refused with `agent_denied` or `agent_suspended`.
- The audit query `GET /v1/audit/invocations?agentId=...&decision=deny` shows the refusals.
- The next reconciliation run reports no `enforcement-mismatch`.

## Escalate

Security on-call owns the decision. Platform on-call executes it.
