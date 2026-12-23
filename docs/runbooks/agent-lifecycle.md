# Agent Lifecycle: Retirement, Departed Sponsors, Recertification (ADR-0012)

**Signal.** One of:

- An agent must be decommissioned.
- A `LifecycleRevocationsPending` alert: credential revocations are waiting for their owner's confirmation.
- A `LifecycleSweepStalled` alert: active agents are past expiry or recertification, so the lifecycle sweep is not running.
- HR or the directory reports that a sponsor left.

**Impact.**

- A retiring agent is refused by every gateway from the first step. Its credentials stay valid in the identity provider until revoked and confirmed.
- A sponsor who left without a successor gets their agents suspended when the grace period ends (5 business days by default, set per profile under `lifecycle`).
- An expired agent, or one overdue for recertification, is suspended by the next sweep.

## Diagnose

| Question | Request |
|---|---|
| Where is a retirement? | `GET /v1/agents/{id}/retirement` |
| Which revocations are pending? | `GET /v1/credential-revocations?status=pending` |
| Who is due for recertification? | `GET /v1/recertifications/due?withinDays=30` (overdue agents included) |
| What happened to an agent? | `GET /v1/audit?entityType=AgentLifecycle&entityId={agentId}` |

## Act

| Situation | Request | Role |
|---|---|---|
| Retire an agent | `POST /v1/agents/{id}/retirement` with `{"reason":"..."}` | Admin |
| Confirm a credential was revoked in the identity provider | `POST /v1/credential-revocations/{id}/confirmation` | IdentityAdmin |
| Record that a person left (HR or SCIM adapter) | `POST /v1/persons/{id}/deactivation` with `{"reason":"HR-123"}` | Pipeline or IdentityAdmin |
| Reassign the sponsor | `PUT /v1/agents/{id}/sponsor` with `{"sponsorId":"...","reason":"..."}` | SponsorAssigner (not yourself) |
| Recertify | `POST /v1/agents/{id}/recertifications` with `{"decision":"renew"}`, or `reduce` / `retire` with `notes` | Approver (not the registrant or the sponsor) |
| Run the sweep now | `POST /v1/lifecycle/sweeps` | Admin |

Retirement steps run in order, and each one commits on its own: deny, revoke contracts and break-glass grants, disable identities and revoke their credentials, then retire. A failed step resumes on the next call or sweep.

With the built-in `external` provisioner (`Registry:Provisioning:Adapter`), every credential revocation waits for its owner. The detail field says what to revoke, for example the client secret or certificate of a principal. Revoke it in the identity provider, then confirm it.

A suspended agent stays suspended after recertification or sponsor reassignment until an approver reactivates it (`POST /v1/agents/{id}/transitions` to `Active`). The activation guards run again.

## Verify

- `GET /v1/agents/{id}/retirement` shows `retired: true` and no pending revocations.
- The gateway policy for each principal shows the agent as not active, with no grants.
- `registry.lifecycle.revocations_pending` and `registry.lifecycle.lapsed_active` return to zero.

## Escalate

The identity provider owner revokes credentials. Security on-call owns overdue revocations for retired or departed-sponsor agents.
