# Audit Event Schema (AU-F01)

Every platform component emits the same audit event (`Platform.Audit.AuditEvent`). Its JSON Schema is
[docs/schemas/audit-event.v1.schema.json](../schemas/audit-event.v1.schema.json). A unit test fails when the schema and
the code disagree: a property in one but not the other, or an event type the schema does not list.

## Event types

| Type | Emitted by | Content |
|---|---|---|
| `mcp.request` | Gateways | One per request, with the final decision, identity, target, data classes and inspection outcome |
| `llm.request` | LLM gateway | One per model call (ADR-0017): identity, credential kind and fingerprint, model, binding, decision, inspection counts, token usage and cost, timings, whether the call fell back to another binding (`failedOver`), and the prompt version the agent declared (`promptVersion`) |
| `mcp-server.call` | MCP servers built on the SDK | One per tool call inside the server (ADR-0020, MS-07): agent, person, persona, tool, data classes, decision and reason, properties removed by persona projection (`redactedSpans`), and time in the server and upstream. Never arguments or results |
| `agent.context` | Agents built on the SDK | One per read, write or deletion of conversation state (ADR-0021, AR-05): the operation in `reason`, the person, persona, conversation id (`entityId`) and trace id. Never conversation content |
| `agent.handoff` | Agents built on the SDK | One per handoff step (AR-F11 to AR-F15): raised with its trigger, acknowledged, fallback, resumed. The staff member who acted is in `actorId` |
| `observability.access` | Control plane | One per trace read, content view, export or pack change (CP-05, OB-S02). The viewer is in `actorId`, the action in `operation`, the trace in `traceId` and the agent in `agentId`; a refused content view has decision `deny` |
| `guardrail.decision` | Gateways | One per request whose inspection found something: outcome and finding keys (ADR-0015) |
| `registry.change` | Registry | One per chained trail entry: entity, action, before/after snapshots, chain hash |
| `identity.lifecycle` | Registry | Agent lifecycle events (ADR-0012): identity created or changed, sponsor changed or departed, scope changed, state changed, recertified, credential revoked or pending; credential issued or issue failed; promoted across class |
| `controls.effective` | Every component | Its effective controls at startup and when an exception ends (ADR-0011) |

## SIEM format: native or OCSF

The SIEM sink (`Siem` section of each gateway) sends security-relevant events in one of two formats, set with
`Siem:Format` ([ADR-0028](../adr/0028-ocsf-siem-format.md)):

| Format | Wire content | Use it when |
|---|---|---|
| `Native` (default) | `audit-event.v1`, as above | The SIEM queries the audit store directly (Microsoft Sentinel on Azure), or you write your own parser |
| `Ocsf` | [OCSF 1.9.0](https://schema.ocsf.io/1.9.0/) events | The SIEM normalizes to OCSF |

The audit record itself is always native: the audit sink refuses `Ocsf`.

Each audit event becomes one OCSF event:

| Audit event | OCSF class | Notes |
|---|---|---|
| A refused credential (`token_invalid`, `token_replayed`, `issuer_not_trusted`, `audience_mismatch`, `credential_missing`, `credential_invalid`, ...) | Authentication (3002), Logon | Disposition Unauthorized, severity Medium |
| `guardrail.decision`; an inspection outcome of `flagged`, `redacted` or `blocked`; `prompt_blocked`, `completion_blocked`, `data_class_mismatch`, `regulated_data_outside_production` | Detection Finding (2004), Create | `finding_info.types` lists the violation kinds; severity High (Medium when only flagged); always an alert |
| `registry.change`, `identity.lifecycle` | Entity Management (3004) | Create, Update or Delete; `entity.data` holds the before and after images |
| Every other event | API Activity (6003) | Read for list/read/get methods and trace reads; Other for tool and model calls |

Common attributes:

| OCSF attribute | From |
|---|---|
| `time`, `timezone_offset` | `timestamp` |
| `metadata.uid`, `metadata.event_code`, `metadata.log_version` | `eventId`, `eventType`, `audit-event.v<schemaVersion>` |
| `metadata.product.feature.name` | `source` (the reporting component) |
| `metadata.correlation_uid`, `trace.uid` | `traceId` |
| `actor.user.uid`, `actor.app_uid`, `actor.app_name` | `subjectId` (or `actorId`), `agentId`, `agentPrincipal` |
| `ai_agent`, `ai_model` (profile `ai_operation`) | The agent; `model`, `modelVersion`, `providerBinding`, `upstreamModel` |
| `api.operation`, `api.service` | `method` (or `operation`), `serverKey` and `serverVersion` |
| `resources` | The tool (`tool`, `serverKey`) and the model, in the Target role |
| `action_id`, `disposition_id` (profile `security_control`) | `decision` and `inspectionOutcome`: Allowed, Modified (redacted) or Denied; Allowed, Corrected, Detected, Blocked, Rejected (throttled), Unauthorized or Error |
| `status_id`, `status_code`, `message` | Success when allowed, otherwise Failure; `reason` |
| `duration` | `durationMs` |
| `unmapped` | Every other non-empty field, under its `audit-event.v1` name (data classes, persona, tokens, cost, inspection counts, chain hash, ...) |

A unit test validates every event type against the official OCSF JSON Schema of its class.

## Versioning rules

- **`schemaVersion` is the major version.** Consumers must check it and refuse versions they do not know.
- **Additive changes keep the version.** A new optional property or a new event type is additive. Consumers must
  ignore properties they do not know.
- **Breaking changes bump the version.** Removing, renaming or retyping a property, making an optional property
  required, or changing what a value means are all breaking.
  - The emitter writes both versions for one release.
  - The previous schema file stays published.
- **Events stay content-free in every version.** Tool arguments, results, prompts and raw tokens never appear. Subjects
  appear as the identity provider's subject identifier, never as a name or an email.
