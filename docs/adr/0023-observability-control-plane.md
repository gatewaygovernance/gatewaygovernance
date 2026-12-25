# ADR-0023: Agent Observability Backend and Control Plane

**Status:** Accepted and built.
**Date:** 2026-11-08

## Context

The control plane behind the gateways' telemetry needs:

- one trace model for the agent layer, stored and searchable (OB-F01, OB-F04, OB-F11, OB-F12, CP-F07);
- OTLP-native ingestion from both gateways, MCP servers and agents (OB-I01, CP-I01);
- drift detection, cost attribution with budget burn alerts, and a dashboard pack per agent with roll-ups (OB-F07 to
  OB-F10, CP-F05);
- feedback on traces, export to evaluation datasets and replay (OB-F13, OB-I06, OB-F15, CP-F06);
- human-handoff spans with reason codes (OB-F14);
- registry metadata for grouping (OB-I05), role-based and audited access (OB-O03, OB-S02, CP-05), and a UI behind
  workforce SSO (CP-I05);
- retention tiers with storage cost per agent (OB-O04, CP-O02);
- asynchronous ingestion with back-pressure that never loses an audit-relevant span (CP-N01, CP-N02, OB-N02).

The gateways already emit what this consumes ([ADR-0014](0014-gateway-telemetry.md),
[ADR-0018](0018-logging-and-audit-completeness.md)). Audit events go once to the SIEM and stay there (OB-I04), and
content capture is decided by the access contract (OB-S01, [ADR-0017](0017-llm-gateway.md) decision 8). Online
evaluation (EV-F07, [ADR-0022](0022-evaluation-harness.md)) was waiting for a trace store.

The work was done unattended, under the standing instruction to choose the most secure option that stays easy to
maintain.

## Decision

### 1. One self-hosted service over PostgreSQL

- **Projects:** `src/Observability/`:
  - `Observability.Core`: the OTLP decoder, span normalization, the trace model, analytics, alerts, packs, export and
    online evaluation;
  - `Observability.Store`: the PostgreSQL store;
  - `Observability.Api`: the service;
  - `Observability.Web`: the control-plane UI (decision 10).
- **Storage:** PostgreSQL, the database the registry and the LLM gateway already run, inside the HIPAA boundary
  (CP-01). Spans are rows with typed columns for every dimension the requirements query, plus a JSON column for the
  remaining allowed attributes.
- *Reason:* a hosted tracing product would put prompt metadata outside the boundary or need a BAA (CP-01, CP-O01), and
  a general tracing backend cannot enforce sponsor scoping, content roles or registry grouping. One small service over
  a database the platform already operates is the least new surface. The organisation's existing tool stays the application logging platform
  and links by trace id (CP-I04).

### 2. Ingestion is OTLP over HTTP and never trusts what it cannot verify

- **Protocol (OB-I01, CP-I01):** `POST /v1/traces` accepts OTLP/HTTP in protobuf or JSON, the formats every collector
  and SDK exports. No proprietary SDK is needed. The OTLP messages are compiled from the published schema
  (`Observability.Core/Otlp/Protos`).
- **Authentication:** every exporter needs a token from a trusted issuer:
  - `Observability.Ingest` is for the platform's OpenTelemetry Collector;
  - `Observability.Ingest.Workload` is for an agent or MCP server exporting directly.
- **Source trust:** the collector receives platform components (gateways, guardrail, registry) on a receiver reachable
  only from platform namespaces. It overwrites `gatewaygovernance.source.trust` with `platform` or `workload`
  (`deploy/monitoring/otel-collector.yaml`), so a workload cannot claim to be a gateway.
  - The boundary is `deploy/monitoring/otel-collector-networkpolicy.yaml`: `:4318` only from the platform namespaces,
    `:4319` only from namespaces labelled `mcp.example/role` `agent` or `mcp-server`. It was missing until the security
    audit of 2026-11. The receivers do not authenticate callers yet: the .NET OTLP exporter sends only static headers,
    so a per-receiver token would be one more shared secret in every platform pod, and the network policy is the control.
  - Platform spans are authoritative for the agent, persona and subject pseudonym, because the gateways derive them
    from validated tokens.
  - Workload spans keep their own claims but are marked unverified. A trace takes its agent from its platform spans.
  - A direct workload exporter is always `workload`, whatever its spans say.
- **Allowlist:** only attributes in the OpenTelemetry GenAI, MCP and platform namespaces are stored. Anything else is
  dropped and counted. Every stored string is masked with the platform's detector packs (CP-02).
- **Content (OB-F05, OB-S01, CP-02):** prompt and completion attributes are kept only when all of these hold:
  - they come from a platform source (the LLM gateway decides capture from the contract);
  - the agent's registry record handles no regulated data;
  - they pass masking again.

  Otherwise they are dropped, and the drop is counted. Content sits in its own column with its own, shorter
  retention, and only the content role can read it.

### 3. Back-pressure, durability and no added latency

- **No added latency (CP-N01):** sources export asynchronously through the OpenTelemetry batch processor and the
  collector, so an agent call never waits on the control plane.
- **Durability:** a request is acknowledged only after its spans are committed. Retries are idempotent, because a span
  is keyed by trace and span id.
- **Back-pressure (OB-N02):** when the configured number of concurrent writes is busy, the service answers `503` with
  `Retry-After`. OTLP exporters retry that response, and the collector's persistent queue holds spans meanwhile.
- **Outages (CP-N02):** stopping the control plane for an hour loses nothing:
  - the collector's file-backed queue keeps the spans;
  - audit events never pass through here (OB-I04).
- **Malformed spans** are rejected through OTLP `partial_success` with a count.
- **Freshness (OB-N01):** a span is queryable as soon as its export is acknowledged.

### 4. Trace model (OB-F01, OB-F04, OB-F12, OB-F14)

- **Structure:** session → trace → spans. Each span has a kind:

  | Kind | Spans |
  |---|---|
  | `agent` | `invoke_agent` |
  | `llm` | `chat`, `text_completion`, `generate_content`, and LLM gateway spans |
  | `tool` | `execute_tool`, and MCP gateway or server spans |
  | `retrieval` | `embeddings`, `retrieval` |
  | `guardrail` | Inspection stages and the guardrail service |
  | `human_handoff` | The agent SDK's `handoff` span, with its reason code |
  | `internal` | Everything else |

- **Agent-to-agent handoffs:** an `invoke_agent` span nested under another agent's span is reported as an
  agent-to-agent handoff in the trace view.
- **Links:** each trace is linked to agent, environment, persona, pseudonymous subject and session. The session is the
  MCP session hash or the agent's `gen_ai.conversation.id`.
- **Agent SDK changes:** the SDK now records the conversation id on `invoke_agent`, and emits a `handoff` span with
  the trigger as reason code.

### 5. Signals, cost, drift and alerts

- **Signals (OB-F06):** per agent and window:
  - latency p50, p95 and p99;
  - error rate, throughput, and saturation (the rate-limit share);
  - tokens and cost;
  - guardrail block rate, tool failure rate, provider fallback rate, cache hit rate and human-handoff rate.
- **Cost (OB-F08):**
  - **Attribution:** by agent, persona, use case (the registry's business theme), model and tool. A trace's model
    cost is split evenly across the distinct tools it called.
  - **Forecast:** month-end spend is the month to date plus the trailing seven-day daily average for the days left.
  - **Burn-rate alerts:** an alert fires when the forecast passes the contract's monthly budget (`warn`), or when
    spend passes 90% of it (`critical`).
- **Drift (OB-F07, CP-F05):** the last 24 hours are compared with the seven days before, per agent, on:
  - online evaluation pass rate;
  - guardrail block rate;
  - tool usage (Jensen-Shannon divergence);
  - output length;
  - refusal and finish-reason distribution (Jensen-Shannon divergence);
  - provider model changes. A response model or model version not seen in the baseline is an unannounced change and
    is `critical`.

  Thresholds come from the agent's pack and can be changed per agent; each change is audited.
- **Alerts (OB-F10):**
  - **Contents:** severity, agent, sponsor, kind, a content-free detail, the trace and a runbook link.
  - **Routing:** they go to the agent's escalation route for that severity, with the sponsor as a parallel target
    (CP-O04). They are published on `sponsor-alerts`, the topic the paging integration already consumes, through the
    existing de-duplicating publisher.

### 6. Packs, roll-ups and registry metadata (OB-F09, OB-O01, OB-I05)

- **Agent metadata:** the registry is read with `Registry.Reader`, and the result is cached for a short time. Nothing
  is copied as a source of truth. This includes:
  - sponsor;
  - risk tier;
  - the regulated-data flag;
  - business theme;
  - escalation routes;
  - the in-force contract's budget.
- **Provisioning:** the standard pack (health, AI signals, cost, drift, guardrails, with default thresholds) is
  provisioned when the registry publishes `identity.created` on `agent-lifecycle`. An agent's first identity is
  created before it can carry traffic, so the pack exists before the first span.
- **Roll-ups:** they group by sponsor, business theme, risk tier or regulated-data flag, for sponsors and governance leads.

### 7. Access is role-based and audited (OB-O03, OB-S02, CP-05, CP-I05)

- **Sign-in:** bearer tokens from the workforce identity provider. The control-plane UI (decision 10) signs users in
  with SSO and calls this API with each user's own token.
- **Roles:**

  | Role | Can |
  |---|---|
  | `Observability.Reader` | See the agents the caller sponsors, matched on their registry identity |
  | `Observability.Operator` | See all agents and change pack thresholds |
  | `Observability.ContentReader` | Read captured content, in addition to a scope from one of the above |
  | `Observability.Feedback` | Attach feedback |
  | `Observability.Exporter` | Export traces as dataset items |
  | `Observability.Replayer` | Replay a trace on a configured target, with `ContentReader` and a scope from Reader or Operator |

- **Audit:** every trace read, content view, export, threshold change and replay is an audit event (`observability.access`)
  carrying the viewer's identity, sent to the SIEM through the fail-closed audit sink. If the sink is not accepting,
  content is not shown (AU-03).

### 8. Feedback, export, replay and online evaluation

- **Feedback (OB-F13, CP-F06):** a rating, flag or comment attaches to a trace and can be queried. Comments are masked
  before storage.
- **Export (OB-I06):** any set of traces, or the flagged ones, exports as an evaluation dataset of `pending` items in
  the harness format:
  - the user message comes from masked captured content, or a placeholder where content was not captured;
  - the expectation is the observed tools and status;
  - the item's `source` is the trace id.

  A reviewer completes each item before it runs (EV-F15).
- **Replay (OB-F15):** `POST /v1/traces/{id}/replays` replays one trace through the evaluation harness:
  - **Item:** the trace becomes the item an export would produce, with its masked message, persona, tools and
    status.
  - **Run:** the harness runs it as one turn on a target deployment's own API, as the harness identity's token for the
    persona. Prompts still come from the store, models through the LLM gateway and tools through the MCP gateway
    (EV-F02, EV-I02).
  - **Score:** the deterministic scorer checks the replay against what the original did (tools in order, status) and
    for regulated data in the answer.
  - **Targets:** operators name each target in configuration (`Observability:Replay:Targets`): an HTTPS deployment of
    one agent in the evaluation environment, with what it changes (a prompt version or a model) and the harness token
    files. A request names a target, never a URL, so the control plane calls nothing else. Only the target's own
    agent's traces replay on it.
  - **Gates:** replay needs captured content, so a regulated-data agent's traces never replay. It needs the replay,
    content and read roles within scope. It is audited (fail-closed) before it runs, and rate limited per caller
    (20 an hour by default), because each replay spends tokens.
  - **Result:** stored linked to the original trace and to the replay's own trace. `GET /v1/replays/{id}` is the
    comparison view: status, reason, model, prompt version, latency, tokens and tools side by side, the scores, and,
    for the content role, the masked text of both answers. The replayed answer is masked and kept as long as captured
    content.

  A whole dataset still compares through `evaluate run` and `evaluate compare` on an export.
- **Online evaluation (EV-F07):** a background job scores a sample of traces whose content was captured. It uses the
  harness's deterministic scorer (regulated-data leak) and, when configured, the pinned judge through the LLM gateway.
  The scores feed the drift signal.

### 9. Retention (OB-O04, CP-O02)

- **Audit-relevant spans** (data access, denials, failures, guardrail blocks and handoffs) are kept 2,192 days (six
  years).
- **Other spans** are kept 30 days, and content 7 days. All three are configurable, and the six-year floor for
  audit-relevant spans is enforced at startup.
- **Purge:** a daily job deletes expired spans and clears expired content. A replay goes with its original trace, and
  its answer expires with content.
- **Storage cost:** `GET /v1/reports/storage` reports bytes and estimated monthly cost per agent at the configured
  price.

### 10. The control-plane UI is server-rendered behind SSO (CP-I05)

- **Shape:** `Observability.Web` serves pages over the API:
  - agents;
  - the dashboard pack (signals, cost and drift);
  - trace search;
  - the span tree with scores, feedback and replays;
  - captured content;
  - the replay comparison view.

  A replay started from a trace's page opens its comparison.
- **Sign-in:** OpenID Connect authorization code flow with PKCE, as a confidential client of the workforce identity
  provider. Roles come from the ID token's `roles` claim, so the UI's app registration carries the same app roles as
  the API's (or both are one registration).
- **Tokens stay on the server (backend for frontend):**
  - the access token lives in the encrypted session cookie, which is `__Host-`, `Secure`, `HttpOnly` and
    `SameSite=Lax`;
  - the browser never holds a token and runs no script;
  - the session ends when its access token expires, so a user removed at the identity provider loses access within
    one token lifetime;
  - the key ring that encrypts the cookie is shared in Redis, so every replica can read it.
- **Registry pages:** `/registry` shows agents, tools, models and what needs attention, read-only.
  - They call the registry with the user's own token. Sign-in redeems its refresh token once for a token with the
    registry's audience, then drops it, so the session cannot be renewed and ends with the shorter token.
  - The user needs a registry role as well as a control-plane role. Without one, the pages say so and nothing is asked
    of the registry.
  - The UI only sends reads. The registry token itself carries all of the user's registry roles, so a compromised UI
    server could act with them until the token expires.
  - An empty `ControlPlaneUi:RegistryUrl` turns the pages off.
  - *Reason:* approving in the UI would need the separation-of-duties rules on screen; reading does not.
- **Authorization:** every page needs `Observability.Reader` or `Observability.Operator`. The content and replay
  controls follow their roles. The API checks every call again with the user's own token, so scoping and audit are
  the API's, not the UI's.
- **Browser hardening:**
  - a content security policy with no script, the UI's own styles only and no framing;
  - `no-store` caching, no referrer;
  - anti-forgery tokens on every form, and sign-out only by a posted form.
- *Reason:* a single-page app would hold tokens in the browser and need script, which widens the attack surface on
  pages that show masked regulated metadata. Server-rendered pages over the same API keep one authorization point.
  Grafana-style dashboards could not apply sponsor scoping or the content role.

## Consequences

- **New items:**
  - the `src/Observability/` projects and `tests/Observability.Tests`;
  - the collector configuration;
  - the `observability` service in compose and Helm, and the `control-plane-ui` image, Helm values and ArgoCD app;
  - the runbook [docs/runbooks/observability.md](../runbooks/observability.md) (CP-O03).
- **Changed:**
  - the agent SDK emits handoff spans and the conversation id;
  - `SponsorAlert` gains an optional runbook link;
  - the harness runs a single item without a dataset (`EvaluationRunner.RunItemAsync`), for replay;
  - the evaluation thresholds require injection resistance at tier 1 as well, so the security subset (regulated-data
    leak and injection) gates every tier (CP-04).
- **Not covered here:**
  - **Agreements:** the BAA (CP-O01) is a process item.
  - **Deployment checks:** storage region (CP-N03), 99.5% availability (CP-N02), the 10× load test (OB-N02) and the
    5-second dashboard query target (OB-N03) are measured in deployment.
  - **Instrumenting existing agents (CP-A01):** this is adoption. Gateway spans already cover them (OB-A01).

## Verification

| Req | Verification |
|---|---|
| OB-I01, CP-I01, OB-F01, OB-F12, OB-F14 | `IngestionTests.OtlpExporter_TracesAppear` (the OpenTelemetry SDK's own OTLP exporter), `OneTrace_SpansAllSources`, `JsonEncoding_IsAccepted`; `NormalizerTests` |
| CP-02, OB-F05, OB-S01 | `NormalizerTests.ContentIsKept_OnlyWhenEveryConditionHolds`, `UnknownAttributes_AreDropped`, `StringsAreMasked`, `WorkloadClaims_AreUnverified`; `QueryTests.RegulatedAgents_KeepNoContent` |
| OB-N01, OB-N02, CP-N02 | `IngestionTests.Saturation_ReturnsRetryableBackPressure`, `Retries_AreIdempotent`, `Spans_AreQueryableOnAcknowledgement` |
| OB-F04, OB-F11, CP-F07 | `QueryTests.Search_ByAnyDimension`, `Session_ReturnsEveryTrace` |
| OB-O03, OB-S02, CP-05 | `AccessTests.Sponsors_SeeOnlyTheirAgents`, `Content_NeedsTheContentRoleAndIsAudited`, `TraceReads_AreAudited`, `PackChanges_AreRestrictedAndAudited` |
| OB-F06, OB-F08 | `AnalyticsTests.Signals_AreComputed`, `Cost_IsAttributedAndForecast`; `QueryTests.BurnRate_RaisesAnAlert` |
| OB-F07, CP-F05, OB-F10 | `AnalyticsTests.Drift_DetectsEachSignal`, `Alerts_AreRouted`; `QueryTests.ModelChange_RaisesARoutedAlert` |
| OB-F09, OB-O01, OB-I05 | `QueryTests.Onboarding_ProvisionsThePack`, `Rollups_GroupByRegistryMetadata` |
| OB-F13, CP-F06, OB-I06 | `QueryTests.Feedback_AttachesToTheTrace`, `Export_ProducesPendingItemsWithoutPhi` |
| OB-F15 | `ReplayTests.Replay_RunsTheTraceThroughTheHarnessAndOpensTheComparison`, `Replay_NeedsTheRolesAndATargetForTheAgent`, `Replay_RefusesATraceWithoutCapturedContent`, `Replay_IsRateLimitedPerCaller`, `Targets_MustBeHttpsAndComplete`; `UiTests.Replay_OpensTheComparisonView` |
| CP-I05 | `UiTests.SignIn_IsAnAuthorizationCodeFlowWithPkce`, `Session_EndsWithItsAccessToken`, `Pages_ShowTheReadersAgentsWithSecurityHeaders`, `UsersWithoutARole_AreRefused`, `Trace_ShowsTheSpanTreeAndContentOnlyForTheContentRole`, `Feedback_NeedsTheAntiforgeryToken` |
| EV-F07 | `QueryTests.OnlineEvaluation_ScoresCapturedTraces` |
| OB-O04, CP-O02 | `NormalizerTests.Retention_FollowsTheClass`, `RetentionFloor_IsEnforced`; `RetentionTests.Purge_RemovesExpired`, `StorageReport_IsPerAgent` |
