# Incident: Compromised Agent Identity (TD-03)

**Signal.** One of:

- DET-001, DET-002, DET-004 or DET-005 fires.
- The identity provider reports leaked credentials.
- A sponsor reports activity they did not cause.

**Impact.** Someone may be acting as the agent, within its grants, until the identity is stopped.

## Diagnose

1. Find the agent: `GET /v1/agents?externalKey=...`, or the `AgentId` in the alert.
2. Scope the activity: `GET /v1/audit/invocations?agentId=...` over the window. Note the tools, the data classes
   observed, and the subjects.
3. Check the identity and its last use: `GET /v1/agents/{id}`, looking at `environments[].lastSeenAt` and `state`.

## Act

1. **Stop it now (EP-01).** Deny the agent at the gateway with
   `PUT /admin/v1/enforcement/agents/{id}` and `{"level":"Denied","reason":"INC-..."}`. See
   [ep01-deny.md](ep01-deny.md).
2. **Stop it at the source.** An identity administrator suspends the affected identity with
   `POST /v1/agents/{id}/identities/{environment}/state` and `{"state":"suspended","reason":"INC-..."}`.
3. **Rotate.** The identity owner revokes and reissues the credential in the identity provider. Federated identities
   need no secret rotation; revoke the federation trust if it was abused.
4. **Retire** the agent if it should not come back. See [agent-lifecycle.md](agent-lifecycle.md).
5. **Notify.** If regulated data was reached, follow [incident-regulated-data.md](incident-regulated-data.md).

## Verify

- Calls are refused with `agent_denied` or `identity_not_active`.
- DET-001 and DET-005 stop firing.
- The registry trail shows the identity state change: `GET /v1/audit?entityType=AgentLifecycle&entityId={id}`.

## Escalate

Security on-call owns the incident. The sponsor and the identity owner are informed within the hour.
