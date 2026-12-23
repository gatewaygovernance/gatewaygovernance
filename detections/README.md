# Detection Pack (AU-03, TD-01)

These detections run over the platform audit stream: the `AuditEvents` table in Azure Data Explorer, or any SIEM
holding events that follow [audit-event.v1](../docs/schemas/audit-event.v1.schema.json).

- `kql/` holds the operational queries, for ADX and Sentinel.
- `sigma/` holds portable Sigma rules for other SIEMs, with the same logic expressed as far as Sigma allows.
  Baseline-based rules exist only in KQL, because Sigma has no aggregation over history.

| Id | Detection | Signal | KQL | Sigma |
|---|---|---|---|---|
| DET-001 | Scope-denial spike per agent | An agent suddenly hits authorization denials (probing, a misconfiguration, or a stolen identity) | yes | yes |
| DET-002 | Volume deviation from the agent's baseline | Calls per hour more than 4 standard deviations above the agent's 14-day hourly baseline | yes | — |
| DET-003 | Data classes outside the agent's pattern | Observed data classes the agent has not returned in 30 days | yes | — |
| DET-004 | Tool sequence outside the contract | Calls to tools the agent is not granted (`not_granted`, `tool_unknown`) across several servers | yes | yes |
| DET-005 | Authentication anomalies | Token replay, untrusted issuers, invalid tokens, or one subject behind many agents | yes | yes |
| DET-006 | Guardrail blocks | Prompt-injection or sensitive-data blocks per agent, from `guardrail.decision` | yes | yes |
| DET-007 | Inactive virtual keys reused | The same refused key (by fingerprint) presented 5+ times in 15 minutes | yes | yes |
| DET-008 | Model denial spike | 10+ `model_not_allowed` refusals for one agent in an hour | yes | yes |
| DET-009 | Prompt injection above baseline | Injection findings in prompts more than 3 standard deviations above the agent's baseline | yes | — |
| DET-010 | Regulated data in model traffic | `completion_blocked`, redacted completions, `data_class_mismatch`, `regulated_data_outside_production` | yes | yes |
| DET-011 | Spend velocity | Spend per hour more than 4 standard deviations above baseline, or an exhausted budget | yes | — |
| DET-012 | Silent provider model change | A binding answers with a model identity not seen from it in 30 days, or more than 5 % of a model's calls fall back | yes | — |

**LLM gateway mapping (ADR-0017 decision 9).** Vendor-neutral OCSF classes for `llm.request` events. With
`Siem:Format: Ocsf` the SIEM sink sends events in these classes ([ADR-0028](../docs/adr/0028-ocsf-siem-format.md),
[mapping](../docs/api/audit-schema.md#siem-format-native-or-ocsf)):

| Event | OCSF class | Severity | Detection |
|---|---|---|---|
| Inactive or unknown virtual key (`credential_invalid`) | Authentication (3002), failure | Medium | DET-007 |
| `model_not_allowed` | API Activity (6003), denied | Low (High on a spike) | DET-008 |
| `prompt_blocked` with prompt injection | Detection Finding (2004) | High | DET-009 |
| `completion_blocked`, or a redacted completion finding | Detection Finding (2004) | High | DET-010 |
| `data_class_mismatch` (data-model-fit), `regulated_data_outside_production` (nonprod-data) | Detection Finding (2004) | High | DET-010 |
| Budget at 100 %, or `budget_exhausted` | API Activity (6003), denied | Medium | DET-011 |
| New `upstreamModel` for a binding, or a high `failedOver` rate | API Activity (6003), other | Medium | DET-012 |
| Any `audit:` control reason | API Activity (6003) | Informational | Existing control-audit reporting |

**Ownership:** the `Registry.DetectionOwner` role owns this content. Every change is reviewed in git.
Each rule names its owner and runbook in its header.

**Health (AU-I01):**

- [kql/HEALTH-detection-rules.kql](kql/HEALTH-detection-rules.kql) reports DET-* rules that failed or stopped running.
- `AuditSourceSilent`, `RegistryAuditExportStalled` and `ReconciliationStale` in
  [alerts.yaml](../deploy/monitoring/alerts.yaml) fire when a source stops sending.
