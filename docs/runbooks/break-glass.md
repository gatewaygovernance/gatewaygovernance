# Break-Glass (Emergency Access)

**Signal.** A clinical, operational or financial emergency needs an agent to use a tool its contract does not grant, now. `BreakGlassActive` reports grants in force.

**Controls.** These come from the active compliance profiles (e.g. HIPAA 164.312(a)(2)(ii)):

- Maximum duration and required approvals per profile.
- Every use is flagged in audit, alerted to the sponsor and forwarded to the SIEM.
- A post-incident review is mandatory.

## Act

1. The requester (editor) asks for the grant: `POST /v1/agents/{agentId}/break-glass` with the tools, persona, data classes, reason (incident id) and duration. The duration is at most the profile's maximum.
2. The approvers approve: `POST /v1/break-glass/{id}/approval`.
   - Distinct approvers are required, at least the profile's count.
   - The requester cannot approve.
   - The grant becomes active when enough approvals are in.
3. The grant reaches gateways in the agent's policy on the next revalidation (30 s), or immediately through `contract-changed`.
4. When the emergency ends, revoke early: `POST /v1/break-glass/{id}/revoke`. Otherwise the grant expires on its own, and gateways enforce the expiry even from cache.

## Post-incident review (mandatory)

- `GET /v1/reports/break-glass-pending-review` lists grants awaiting review.
- The reviewer records the outcome: `POST /v1/break-glass/{id}/review`.
- Attach the audit extract: `GET /v1/audit/invocations?agentId=...&from=...&to=...`. Break-glass calls carry `breakGlass: true`.

## Escalate

The incident commander requests. Approvers are named in the profile's approval rules.
