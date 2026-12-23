# Runbook: claims assistant

Inherited from the agent scaffold (AR-O02, ADR-0021). Extend it for this agent's domain; do not remove a section.

Find a turn by its trace id. Every result, handoff payload and audit event carries one, and the trace joins the agent
to both gateways.

## Outage of the agent

**Signals:** `/readyz` fails, `agent.turns` drops to zero, or the gateways' dashboards show no calls from this agent.

1. Check readiness detail. A failing `audit` check means the audit pipeline is down, so the agent refuses turns rather
   than run unaudited. Restore audit first (see the platform audit runbook).
2. A failing `identity-providers` check means the issuer metadata is unreachable. Check egress to the identity
   authority.
3. Check the workload identity: `agent_identity_unavailable` results mean the projected token cannot be exchanged.
   Confirm the pod's service account federation with the identity team.
4. Pods are stateless, so a restart or a rescale loses nothing. Conversations live in the state store.

## Wrong answer to a user

1. Get the trace id from the user's reference or the handoff payload.
2. Find the `chat` span: `agent.prompt.version` names the prompt version that answered. Compare it with the approved
   version in the prompt store.
3. If the prompt is at fault, point the store's label back to the last good version. Agents pick it up within a
   minute, with no deploy.
4. Add the case to `tests/<Name>.Tests/evaluation/cases.json`, so the evaluation gate catches a regression.
5. If a person was harmed or misled, follow the incident process. The audit events (`agent.context`,
   `agent.handoff`) and the gateways' `llm.request` and `mcp.request` events give the full record, without content.

## Model provider outage

**Signals:** `failed` turns with `upstream_unavailable` or `upstream_timeout` from the LLM gateway.

1. The LLM gateway fails over between bindings of the same model. Check its runbook first.
2. The agent never calls a provider directly and has no provider key, so there is nothing to switch here.
3. If the outage is long, members' turns keep failing with a retry message. Consider a planned handoff notice in the
   front door.

## Guardrail block storm

**Signals:** a spike in `agent.handoffs` with the trigger `guardrail_block` or `high_risk_output`, or
`content_unsafe` or `inspection_blocked` refusals.

1. Every block hands the conversation to a person. Check the receiving queue's capacity.
2. Look at the triggers by persona. External personas are held to stricter thresholds (content-safety).
3. A prompt change is the usual cause: compare `agent.prompt.version` before and after the spike, and roll the label
   back if needed.
4. Thresholds and detector packs are platform controls. Raise a change with the guardrail owners. Do not ask for the
   control to be turned off.

## Handoffs not acknowledged

**Signals:** `agent.handoff` audit events with `fallback:hold` or `fallback:close`.

1. The receiving channel did not acknowledge within the route's SLA. Members were told to wait, or were given next
   steps and a reference.
2. Check the channel's health, the channel endpoint in `Handoff:Channels`, and the route in the agent's contract.
3. Staff return a task with `POST /v1/handoffs/{id}/resumption`, with a staff persona and the handoff's receiving role
   in their token. The agent never resumes on its own.
