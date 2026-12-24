# ADR-0017: LLM Gateway

**Status:** Accepted for build. The open questions were settled on 2026-11-06 (see Resolved questions). All five slices are built (see below).
**Date:** 2026-11-06

## Context

The MCP Gateway and the Registry were built first. The LLM Gateway is the next component. It is the single path from an agent to any language model, the
way the MCP Gateway is the single path from an agent to any tool.

What already exists for it:

- **Registry prerequisites** ([ADR-0016](0016-registry-prerequisites-llm-gateway.md)), all built:
  - the model catalog (`/v1/models`) and the routing allowlist (`GET /v1/gateway/models/allowlist/{principalId}`);
  - budgets in contract terms, carried in `EffectivePolicyDto.Budgets` (`PolicyBudgetDto`: persona, tokens per day,
    spend per month, currency);
  - gateway credentials: `mcpk_` keys, stored as hashes, validated with `POST /v1/gateway/credentials/introspection`;
  - the `captureContent` flag on grants;
  - escalation routes in `EffectivePolicyDto.Escalation`.
- **The controls framework** ([ADR-0011](0011-control-configuration.md)): one controls file per component, modes
  `enforce` / `audit` / `off`, exceptions, profile `requiredControls`, tier floors, `Integrations`, and the
  `controls.effective` report. It already anticipates `controls/llm-gateway.yaml`, `Integrations:LlmGateway` and a
  `models` override target.
- **The guardrail** ([ADR-0015](0015-guardrail-component.md)): `Platform.Guardrail` in library mode, or `Guardrail.Api`
  in service mode with the v1 contract. It was extracted so both gateways run the same detectors at the same version.
- **Telemetry** ([ADR-0014](0014-gateway-telemetry.md)) and **audit** ([ADR-0006](0006-audit-pipeline.md)): one
  attributed call span, keyed subject pseudonyms, a sampler that keeps denials, the error-class contract, and the
  payload-free, fail-closed audit sink in `Platform.Audit`.

**Gaps this ADR has to close:**

- **Control IDs need settling.** The control IDs below keep the existing `LG-` IDs where one is tied to a registry
  capability, and use `PL-` IDs otherwise. The `PL-` IDs are final (resolved question 1).
- **Shared code still lives in MCP gateway projects.** The identity providers, token validation, the Redis state
  helpers, the enforcement store, the rate limiter, the registry policy client and the telemetry sampler are all in
  `Gateway.*`. ADR-0011 forbids one component referencing another.
- **Two registry DTOs are in `Registry.Contracts`:** `ModelAllowlist` / `AllowedModel` and
  `CredentialIntrospection`. A gateway may reference only `Platform.Policy` (ADR-0011 decision 4).

Each decision states its reason. The questions the user settled are at the end.

## Decision

### 1. A separate component that references only `Platform.*`

- **Projects:** `src/LlmGateway/` holds `LlmGateway.Host`, `LlmGateway.Pipeline` (stages), `LlmGateway.Providers`
  (upstream adapters) and `LlmGateway.Budgets`. None references a `Gateway.*` or `Registry.*` project.
- **Shared code moves first.** What both gateways need moves verbatim into `Platform.*`, with no behaviour change, and
  the MCP gateway's tests guard the move:
  - identity providers and token validation → `Platform.Identity`;
  - the Redis state helpers, enforcement store and rate limiter → `Platform.State`;
  - the registry policy client and policy cache → `Platform.Policy.Client`;
  - the sampler and subject pseudonymizer → `Platform.Observability`.
- **DTOs move too:** `ModelAllowlist`, `AllowedModel` and `CredentialIntrospection` move to `Platform.Policy`. The
  wire format does not change.
- *Reason:* copying this code would put two versions of token validation and enforcement in the stack, and security
  fixes would land in one of them only. Moving it is mechanical and keeps the MCP gateway's existing test coverage on
  the moved code.

### 2. Request flow

The pipeline mirrors the MCP gateway, so operators reason about one shape:

```text
Audit (outermost) ─ Identity ─ Enforcement (EP-01) ─ Policy ─ Request validation ─ Model routing
  ─ Rate limit ─ Budget reserve ─ Prompt inspection ─ Upstream call ─ Completion inspection ─ Budget settle
```

| Stage | What it does | Refusal |
|---|---|---|
| Audit | Opens the call span and guarantees exactly one `llm.request` event, whatever happens | `audit_unavailable` (503) |
| Identity | Authenticates the virtual key or the workload token, and the optional subject token (decision 4) | `401` |
| Enforcement | Honours EP-01 deny-agent and deny-all from the shared enforcement store | `agent_denied` |
| Policy | Loads the effective policy and the allowlist for the principal | `policy_unavailable` (fail closed) |
| Request validation | Size limits, known fields only, refused features (decision 3) | `request_invalid`, `feature_refused` |
| Model routing | Resolves the requested model to an allowlisted model, version and provider binding (decision 5) | `model_not_allowed` |
| Rate limit | Requests and tokens per minute per agent | `rate_limited` (429) |
| Budget reserve | Reserves the worst-case tokens and spend against every applicable budget (decision 6) | `budget_exhausted` (429) |
| Prompt inspection | Guardrail over every message (decision 7) | `prompt_blocked` |
| Upstream call | Calls the provider with the gateway's own credential, streaming if asked | `upstream_*` |
| Completion inspection | Guardrail over output text and tool-call arguments, windowed when streaming | `completion_blocked` |
| Content safety | Category scores against the tier and persona thresholds, in the same guardrail call ([ADR-0019](0019-content-safety.md)) | `content_unsafe` |
| Budget settle | Replaces the reservation with the provider-reported usage | — |

- **Errors** use the provider-compatible error body (for the OpenAI shape, `{"error": {"type", "code", "message"}}`),
  with `code` set to the gateway reason code. Every reason belongs to one of the four ADR-0014 classes, and
  `GatewayReasonClasses` gains the LLM reasons.
  - *Reason:* agent SDKs already surface that body, so a refusal reaches the developer without custom client code.
- **The gateway never executes tools.** A completion that asks for a tool call goes back to the agent, which calls it
  through the MCP gateway. *Reason:* one path to tools, governed in one place, and no dependency between the two
  gateways.

### 3. Supported provider APIs

**Inbound (what agents call):**

| Surface | Endpoints | v1 |
|---|---|---|
| OpenAI-compatible | `POST /v1/chat/completions` (streaming and not), `POST /v1/embeddings`, `GET /v1/models` | Yes |
| Anthropic Messages-compatible | `POST /v1/messages` | Later, as a second inbound adapter (resolved question 2) |
| OpenAI Responses-compatible | `POST /v1/responses` | Later |

- `GET /v1/models` returns only the caller's allowlist.
- **Each inbound surface is an adapter** onto one internal request shape (messages with roles, content parts, tool
  definitions, tool calls, sampling parameters, output limit, stream flag). Stages see only the internal shape.
- **Refused by default (control PL-08):** request features that move data or tools outside the gateway's view:
  - provider-hosted tools, such as web search, code execution, file search, and remote MCP connectors run by the
    provider;
  - provider-side state, such as stored responses, threads, uploaded files and assistants;
  - batch and fine-tuning endpoints.
  - *Reason:* a provider-hosted tool lets the model reach systems that the MCP gateway never sees, and provider-side
    state keeps prompts past the catalog's retention terms.
- **Content the guardrail cannot read** (images, audio, files) is refused by default (control PL-06). A model binding
  may accept a modality only where the control is lowered for that model, with an exception.
  - *Reason:* the guardrail is text-only. Accepting what cannot be inspected would make the inspection control a gap
    that nobody sees in the report.

**Outbound (what the gateway calls):** providers sit behind `IModelProvider`.

| Adapter | Covers | Ships |
|---|---|---|
| `openai-compatible` | OpenAI, Azure OpenAI (path and api-version templates), and self-hosted servers such as vLLM, TGI and Ollama | v1 |
| `anthropic` | Anthropic Messages | v1 |
| `bedrock`, `vertex` | Cloud model platforms with their own signing | Later, as signed plugins, like gateway identity provider types |

- **Provider bindings** are gateway configuration, in `config/llm-gateway/providers.yaml`, delivered by the pipeline:

  ```yaml
  # config/llm-gateway/providers.yaml
  bindings:
    - model: example-chat-large          # registry model catalog key
      version: "2026-09-01"              # must be one of the catalog versions
      adapter: openai-compatible
      endpoint: https://models.example/v1
      upstreamModel: chat-large-2026-09-01
      credential: { secretRef: model-vendor-key, header: Authorization, scheme: Bearer }   # mounted, like ID-07
      region: eu-west
      limits: { maxInputTokens: 128000, defaultMaxOutputTokens: 2048, maxOutputTokens: 8192 }
      pricing: { currency: USD, inputPer1M: 2.50, outputPer1M: 10.00, cachedInputPer1M: 1.25 }
  ```

- **Provider credentials never reach agents,** and an agent's own credential is never forwarded upstream.
  *Reason:* agents hold only a revocable gateway credential, so revoking an agent never requires rotating a vendor
  key, and a leaked agent key cannot be used against the vendor directly.

### 4. Identity: virtual keys and workload identity

Every call carries one agent credential, of one of two kinds:

| Kind | Presented as | Validated by |
|---|---|---|
| Virtual key | `Authorization: Bearer mcpk_…`, which is what an OpenAI-style SDK sends as its API key | Registry introspection, cached |
| Workload identity | `Authorization: Bearer <JWT>` from the agent's IdP, the actor token of the MCP gateway | The shared identity providers: signature, issuer, audience, expiry, EB-02 scopes, HI-05 claim screening |

- **Introspection cache:** an active result is cached for at most 60 seconds, and an inactive one for 10 seconds. A
  revoked key therefore stops working within a minute. Only the key's SHA-256 is used as the cache key.
- **Subject token:** an agent acting for a person sends the subject token in the same header the MCP gateway uses
  (`Identity:SubjectTokenHeader`). The persona comes from it, as in the MCP gateway. Without one, the call runs as the
  `system` persona (resolved question 3). When the contract grants or budgets by persona, a `system` call needs a
  grant or budget of its own (`system_persona_not_granted`), and any finding from a regulated profile's packs blocks
  it (`regulated_data_without_subject`).
- **Virtual keys are refused at high tiers (control PL-02).** In `enforce`, an agent at or above
  `settings.minimumTier` (default 3) must use workload identity.
  - *Reason:* a virtual key is a bearer secret that lives up to 90 days and can be replayed from anywhere until it is
    revoked. A workload token lives minutes and is bound to the workload by its IdP. Keys remain available for
    low-tier agents and tools that can send only an API key.
- **Standalone:** `Integrations:Credentials: file` reads key hashes and their principals from a mounted secret, in the
  shape of the introspection response. As with `FilePolicySource`, this gives enforcement without governance, and the
  report says so.

### 5. Model routing through the allowlist (LG-06)

- **The request names a catalog key,** optionally pinned as `key@version`. The gateway never accepts a raw vendor model
  id.
- **Resolution:**
  1. The key must be in the principal's allowlist. Otherwise `model_not_allowed`.
  2. The version must be in the allowlisted versions. Unpinned requests use the binding's version.
  3. A provider binding must exist for that key and version. Otherwise `model_unbound`, which is a configuration error
     reported at startup as well.
- **The allowlist is cached** for the policy TTL, like the effective policy. If it cannot be fetched and no cached
  copy is valid, the call fails closed.
- **Failover** goes only to another binding of the *same* model key and version, for example another region. Failover
  to a different model is off by default.
  - *Reason:* the allowlist, the data-class check, and evaluation scores all apply per model. Silent fallback to
    another model would change behaviour without the approvals that model needs.
- **Detected data versus the model (control PL-07).** Prompt inspection reports finding kinds. The profile maps
  detector packs to data categories (a new `packCategories` section). A finding whose category is not among the
  model's data classes blocks the call.
  - *Reason:* the allowlist proves the agent's *grants* fit the model. It cannot stop an agent pasting data from
    elsewhere. This check covers that, using detectors the stack already runs.
- **Non-production identities (ID-01):** in a non-production environment, any finding of a regulated category blocks,
  whatever the inspection mode. This repeats the registry's ID-01 filter at the gateway, as the MCP gateway does.

### 6. Budgets (LG-04) and their state store

**What is enforced:** every `PolicyBudgetDto` that applies to the call. That is the agent-wide budget (`Persona: null`)
and the caller persona's budget. A call must fit all of them.

**Windows:** tokens per day reset at 00:00 and spend per month on the 1st, both in `Budgets:TimeZone` (default UTC).
*Reason:* calendar windows match how finance reports and how sponsors read a budget. A rolling window is harder to
explain and no more secure.

**Accounting:**

- Tokens are input plus output, as the provider reports them. That includes cached input and reasoning tokens.
- Spend is tokens × the binding's `pricing`. The gateway does no currency conversion. A spend budget whose currency
  the binding does not price is refused as `budget_currency_unpriced`, and the startup report lists the mismatch.
  - *Reason:* conversion rates are another input that someone would have to own and that could quietly undercount
    spend.

**Algorithm: reserve, then settle:**

1. **Reserve** before the upstream call: estimated input tokens plus the output limit. A request without
   `max_tokens` gets the binding's `defaultMaxOutputTokens`, and one above `maxOutputTokens` is refused. The
   reservation is atomic and conditional: it succeeds only if every applicable budget has room.
2. **Settle** after the call: the reservation is replaced with the provider's reported usage. For streams the gateway
   always asks the provider for final usage (for example `stream_options.include_usage`).
3. **Timeouts and missing usage:** every attempt that timed out (including one failed over from) and every answer
   without usage are charged the reserved worst case, since the provider may have run them in full; spend is priced
   at the serving binding's rates when they are in the reservation's currency, and at the reservation's otherwise.
   **No usage reported** (aborted stream, provider fault): the gateway charges input plus the output tokens it counted
   in the stream. It never charges zero.

*Reason:* reserving the output limit up front means concurrent calls cannot overrun a budget together. The only error
left is the input estimate, which is small and bounded.

**Alerts:** at 80 % and 100 % of any budget, the gateway raises a `warn` sponsor alert with the agent's route for
that severity, following ADR-0016.

**State store: PostgreSQL** (`Integrations:Budgets: postgres`):

- one counter row per budget and window, updated with a conditional `UPDATE … WHERE used + :reserve <= limit`;
- an append-only usage ledger (agent, persona, model, tokens, cost, window, trace id), which also serves chargeback
  reports.

**Rate limits** (requests and tokens per minute) stay in Redis, using the shared rate limiter.

*Reason:* a monthly spend counter must survive restarts and evictions. If a Redis flush reset it, the budget would
fail open. A database round trip adds a few milliseconds to a call that takes seconds. Per-minute limits are the
opposite case: losing them for a minute is harmless, and they need Redis speed.

**Failure:** if the budget store is unreachable, LG-04 in `enforce` refuses the call (`budget_unavailable`, 503). In
`audit` it allows the call and records it. `memory` is a development escape, refused in `prod`.

### 7. Guardrail hooks on prompts and completions

- **Same guardrail, same version:** `Integrations:Guardrail: library` (default, in process) or `service`, which calls
  `Guardrail.Api` `POST /v1/inspect` with the gateway's workload token (`Inspection:Guardrail:Scope`). Unreachable,
  slow or malformed is a finding at the strictest of the setting, the profiles' modes and the policy floors, and it
  always blocks where injection scanning, PL-07, ID-01 or the `system` rule applied, so block fails closed (GR-N02).
- **Two hooks, two controls:**
  - **Prompt inspection (PL-04).** Detectors run over every message. Prompt-injection scanning runs over `user` and
    `tool` messages and any retrieved content, because tool results are where indirect injection arrives. It does not
    run over the agent's own `system` message.
  - **Completion inspection (PL-05).** Detectors run over the output text and over tool-call arguments, because PII
    leaving through a tool call is still leaving.
- **Policy:** the inspection mode (`sample`, `flag`, `redact`, `block`) is a setting of each control. The effective mode
  is the strictest of the profile default, the setting and the `Inspection:Policy` rows for the agent's tier and
  persona (ADR-0015 decision 3). Agents can only raise it.
- **Redaction** replaces the finding with `[REDACTED:<kind>]` before the text is sent upstream or back to the agent.
  Prompt inspection covers every field forwarded upstream (tool names, descriptions and schemas, which are also
  scanned for injection; `tool_choice`, `response_format`, `stop`, message names). JSON, including tool-call
  arguments both ways, is inspected decoded, value by value after its property name; a value is redacted by rewriting
  it, a finding in a name blocks, and arguments that are not JSON fail closed.
- **Streaming:** completions are inspected over a held-back window (`Inspection:Streaming:WindowChars`, default 512,
  never smaller than the longest detector match).
  - Text is released only after its window has been inspected.
  - In `block`, a finding ends the stream with an error event carrying `completion_blocked`.
  - In `redact`, the held window is rewritten before release.
  - Each inspection also reads up to a window of already-released text, so a label released earlier still marks its
    value; a finding that starts in released text cannot be redacted and blocks. Text is released in half-window steps.
  - Entity recognition, when enabled, inspects at sentence boundaries.
  - *Reason:* pattern detectors find matches of bounded length, so a held window is as safe as buffering the whole
    answer while keeping the stream usable. Inspecting only after the stream ends would release what it finds.
- **Suppressions** gain a `model` scope beside `server` and `tool`. ADR-0015's owner, expiry and 180-day limit apply
  unchanged.
- **Contract change (additive, still v1):** `GuardrailContextV1` gains optional `Hook` (`llm.prompt`,
  `llm.completion`) and `Model` fields. Older services ignore them.

### 8. Content capture

- **Audit events never carry content.** This is a core invariant (ADR-0006), unchanged.
- **Telemetry may capture prompts and completions only when all three hold:**
  1. `Telemetry:ContentCapture` is `permitted`. The default is `never`.
  2. Every enforceable grant of the agent has `captureContent: true` (resolved question 5). An agent with any grant over
     regulated data can therefore never capture, because ADR-0016 forbids the flag on those grants.
  3. No active profile forbids it (`contentCapture: forbidden`).
- **When captured,** content is redacted first with every configured pack, whatever the inspection mode. It is
  truncated at `Telemetry:ContentCaptureMaxBytes` (default 16 KiB) and recorded as the OTel GenAI opt-in attributes
  (`gen_ai.input.messages`, `gen_ai.output.messages`).
- *Reason:* a prompt can contain anything the agent's tools ever returned, so it is safe to capture only when every
  source of that data allows it. Deriving the rule from existing grants needs no new registry field and no new
  approval path.

### 9. Audit events and SIEM mapping

**Audit event:** a new `llm.request` event type in `audit-event.v1`. This is an additive change under the schema's
versioning rules. One event is written per call, with its final decision (`allow`, `deny`, `throttle`, `error`).

| Field group | Fields |
|---|---|
| Who | agent, environment, principal, persona, subject (as in `mcp.request`), credential kind, credential id (keys only, never the key) |
| What | operation (`chat`, `embeddings`), model key and version, provider binding, upstream model, stream flag, finish reason |
| Decision | decision, reason, control audit reasons (`audit:<control>:<reason>`) |
| Inspection | outcome and finding counts by kind, per hook |
| Usage | input, output and cached tokens; cost and currency; the most-consumed budget's utilization |
| Timing | gateway ms, upstream ms, time to first token |
| Correlation | trace id, request id |

**Other events:**

- `guardrail.decision` events for each hook that finds anything, with `hook: llm.prompt` or `llm.completion`.
- `controls.effective` at startup and at exception expiry.

**SIEM sink:** the existing best-effort sink, with the same rule: any non-allow decision, any inspection finding,
budget threshold crossings, and introspection of an inactive key.

**SIEM mapping:** the [detection pack](../../detections/README.md) gains a mapping table in vendor-neutral OCSF
classes, plus new rules.

| Event | OCSF class | Severity | Detection |
|---|---|---|---|
| Inactive or unknown virtual key presented | Authentication (3002), failure | Medium | DET-007: repeated inactive-key use per source |
| `model_not_allowed` | API Activity (6003), denied | Low (High on a spike) | DET-008: denial spike per agent |
| `prompt_blocked` with prompt-injection | Detection Finding (2004) | High | DET-009: injection findings per agent above baseline |
| `completion_blocked`, or a redacted regulated finding | Detection Finding (2004) | High | DET-010: regulated data in completions |
| Budget at 100 %, or `budget_exhausted` | API Activity (6003), denied | Medium | DET-011: spend velocity against the agent's baseline |
| PL-07 data-class mismatch | Detection Finding (2004) | High | Part of DET-010 |
| Any `audit:` control reason | API Activity (6003) | Informational | Existing control-audit reporting |

**Telemetry (ADR-0014 conventions):**

- **Span:** one `chat {model}` (or `embeddings {model}`) span with `gen_ai.operation.name`, `gen_ai.provider.name`,
  `gen_ai.request.model`, `gen_ai.response.model`, `gen_ai.usage.input_tokens`, `gen_ai.usage.output_tokens` and
  `gen_ai.response.finish_reasons`. It also carries `llm_gateway.*` attributes matching ADR-0014's agent, persona,
  pseudonym, decision, outcome class and timing set.
- **Sampling:** every call sends data to a model, so every call is data access and is always sampled.
- **Pseudonyms:** the subject pseudonym uses the same `Telemetry:SubjectHmacKey` as the MCP gateway, so one person's
  tool calls and model calls correlate.
- **Metrics:** `llm_gateway.requests` (agent, model, outcome class), `llm_gateway.tokens` (agent, model, type),
  `llm_gateway.cost` (agent, model, currency), `llm_gateway.guardrail.blocks` (agent, model, hook) and
  `llm_gateway.budget.utilization` (agent, budget).

### 10. Controls (`controls/llm-gateway.yaml`)

**Core invariants,** which are not in the controls file:

- authentication of the agent credential;
- deny-by-default routing: no allowlist entry, no call;
- fail-closed audit;
- no content in audit;
- provider credentials never exposed, and agent credentials never forwarded;
- TLS to providers. `AllowInsecureBackends` remains the development escape for a local model server, refused in `prod`.

**Controls,** each defaulting to `enforce` as ADR-0011 requires:

| ID | Control | Audit | Targets | Settings |
|---|---|---|---|---|
| LG-06 | Model routing allowlist | Yes, via exception or shadow period (`allowPolicyOverrides`); `off` refused, like MG-02 | agents, models | `failover: same-model` |
| LG-04 | Budgets (tokens per day, spend per month) | Yes, via exception or shadow period | agents | `timeZone`, `alertThresholds: [0.8, 1.0]` |
| PL-02 | Workload identity required at high tiers | Yes | agents | `minimumTier: 3` |
| PL-03 | Request and token rate ceilings | Yes, via exception or shadow period | agents, models | `requestsPerMinute`, `tokensPerMinute` |
| PL-04 | Prompt inspection | Yes (findings are flagged, not acted on) | agents, models | `mode`, `packs`, `scanInjection` |
| PL-05 | Completion inspection | Yes | agents, models | `mode`, `packs`, `streaming.windowChars` |
| PL-06 | Refuse content the guardrail cannot inspect | Yes | models | `allowedModalities` |
| PL-07 | Detected data class must fit the model | Yes | agents, models | — |
| PL-08 | Refuse provider-hosted tools and provider-side state | No | models | — |
| PL-11 | Content safety on answers ([ADR-0019](0019-content-safety.md)) | Yes | agents, models | `categories`, `thresholds` |
| EB-02 | Workload tokens carry the required scopes | Yes | providers | as in the MCP gateway |
| HI-05 | No sensitive data in token claims | Yes | providers | as in the MCP gateway |
| ID-01 | Non-production identities: regulated findings block | Yes | agents | — |
| SP-07 | MFA on the admin plane | No | — | — |

- **Tier floors** (ADR-0012 `tierControls`) can raise any of these per agent. The suggested profile starter is
  LG-04, PL-04, PL-05 and PL-07 at `enforce` from tier 3.
- **`models` becomes a supported override target,** as ADR-0011 decision 5 anticipated.

### 11. Independent deployment

- **Image and chart:** `deploy/docker/llm-gateway.Dockerfile`, deployed with the existing `platform-service` chart and
  a new `deploy/helm/values/llm-gateway.yaml`, as the guardrail is. No new chart.
  - *Reason:* one chart already carries controls, identity, availability and network policy. A second chart would
    duplicate all of it.
- **Network policy:**
  - ingress from agent namespaces only;
  - egress only to the registry, the guardrail service, Redis, PostgreSQL, the audit and SIEM transports, and the
    provider endpoints.

  Provider endpoints are named hosts, which a plain `NetworkPolicy` cannot express, so egress to them goes through
  the adopter's egress gateway or an FQDN-aware CNI (resolved question 6). Providers receive only the gateway span's
  `traceparent`, never inbound `tracestate` or `baggage` (dropped on arrival), and the provider client follows no
  redirects, so the binding's credential never reaches another host.
- **Integrations** (ADR-0011 decision 4). Each is required and explicit, and contradictory settings refuse startup:

  ```yaml
  Integrations:
    Policy: registry          # registry | file
    Credentials: registry     # registry | file
    Guardrail: library        # library | service
    Budgets: postgres         # postgres | memory (Development only)
    Siem: event-hubs          # event-hubs | http | none
  ```

- **Standalone (no registry):** `Policy: file` reads the ADR-0011 static policy shape, extended with a `models` list per
  agent that stands in for the allowlist. `Credentials: file` reads key hashes. Approvals, vendor-agreement checks
  and lifecycle exist only with the registry, and the report says so.
- **Pipeline:** the image validates its own files with `--validate-controls`, and with `--confirm-exceptions` when the
  registry is deployed. That covers the controls file, the provider bindings, binding versions against the catalog,
  and pricing currencies against budget currencies. The admin plane serves `GET /admin/v1/controls`.
- **The MCP gateway is unaffected** by whether an LLM gateway is deployed, and the reverse. Neither has an
  `Integrations` entry for the other.

## Consequences

- An agent reaches any model through one governed path. It holds one revocable credential, and its model use is
  limited by the catalog, its contract budgets, and the same guardrail as its tool calls.
- **Registry:** no new entities. The only registry-side changes are moving the two DTOs to `Platform.Policy`, and a
  profile `packCategories` section for PL-07.
- **New configuration:**
  - `controls/llm-gateway.yaml`;
  - `config/llm-gateway/providers.yaml`;
  - `Integrations:Credentials`, `Integrations:Budgets` and `Integrations:Guardrail`;
  - `Telemetry:ContentCapture`;
  - profile `contentCapture` and `packCategories`;
  - a `model` scope on suppressions.
- **Schemas:** `llm.request` in `audit-event.v1`, and `Hook` and `Model` in `GuardrailContextV1`. Both are additive.
- **Operations:**
  - the LLM gateway owns a small PostgreSQL schema (budget counters and the usage ledger);
  - five new detections, DET-007 to DET-011;
  - a runbook for provider outage and budget exhaustion, extending TD-03.
- **Build order, in five slices:**
  1. Move the shared `Gateway.*` code and the two DTOs into `Platform.*`, with no behaviour change.
  2. Host, identity (virtual keys and workload identity), routing, the `openai-compatible` adapter, non-streaming
     chat, audit and telemetry.
  3. Prompt and completion inspection, including streaming windows, and PL-06 / PL-08.
  4. Budgets, the PostgreSQL store, rate ceilings and alerts.
  5. The `anthropic` adapter, embeddings, standalone file sources, the Helm values, detections and the runbook.
- **Slice 1 (built).** What moved, and what deliberately stayed in the MCP gateway:
  - `Platform.Identity`: providers, validators, metadata freshness, plugins, EB-02 scope enforcement and the replay
    guard. They throw `IdentityRejection` (same statuses and reasons); the dual-token stage converts it to the
    JSON-RPC `GatewayRejection`. The dual-token stage and credential forwarding stay. Identity plugins now build
    against `Platform.Identity`.
  - `Platform.State`: state selection, the enforcement store and the rate limiters. Redis keys and channels are
    unchanged. The publishing enforcement decorator (it counts on the MCP gateway's meter) and the stages stay.
  - `Platform.Policy.Client`: the registry client, token sources, `IPolicyProvider` / `IPolicySource` and the
    two-tier cache. The cache records lookups on a counter the host supplies (`PolicyCacheMetrics`), so metric names
    stay per gateway. Exception confirmation and the MCP invalidation handlers stay.
  - `Platform.Observability`: the sampler, the subject pseudonymizer and `TelemetryOptions`.
  - `Platform.Policy`: `ModelAllowlist`, `AllowedModel`, `CredentialIntrospectionRequest` and
    `CredentialIntrospection`.
- **Slice 2 (built).** `src/LlmGateway/` holds `LlmGateway.Pipeline` (request shape, stages, controls, registry
  sources), `LlmGateway.Providers` (the `openai-compatible` adapter) and `LlmGateway.Host` (the OpenAI-compatible
  surface and composition root). Built as decided, with these details:
  - Virtual key introspection results are cached by the key's SHA-256 (active at most 60 s and never past expiry,
    inactive 10 s). Audit records a `sha256:` fingerprint of the key, never the key. An agent with no risk tier is
    treated as high tier for PL-02.
  - `GET /v1/models` runs the audited identity, policy and enforcement stages, then lists the allowlist.
  - Provider error bodies are never relayed (they may echo input): a 4xx is `upstream_error` (502), and 429, 5xx,
    unreachable and timeout fail over to the next binding of the same model version.
  - `AllowedModel` gains the model's `DataClasses` (additive wire change), recorded in audit and used by PL-07.
  - Streaming was refused until slice 3 added windowed completion inspection, so no token left uninspected.
  - Shared code moved for it: `AddPlatformIdentity`, the HI-05 claim scanner (`Platform.Guardrail.Claims`),
    `PolicyControls` and `RegistryExceptionVerifier` (`Platform.Policy.Client`), and a `models` control target.
- **Slice 3 (built).** Prompt (PL-04) and completion (PL-05) inspection, streaming windows, PL-07 and ID-01. Details:
  - Defaults: sensitive-data findings `redact`, so detected data never reaches a provider or an agent unmasked;
    prompt injection `block`. The profiles' mode for a pack, the `Inspection:Policy` floor and a guardrail service's
    action can only raise a finding's mode.
  - An unreachable, slow or malformed guardrail, or text over `Inspection:MaxInspectedCharacters`, blocks wherever the
    mode would redact or block, because text that was not inspected cannot be redacted (GR-N02).
  - PL-07 uses the profiles' existing detector map (`DetectorRuleDto.Findings`: finding kind to data classes) instead
    of a new `packCategories` section. A finding from a profile pack whose kind is unmapped, or whose classes are not
    all among the model's `DataClasses`, does not fit.
  - ID-01 has no class-to-category map at the gateway, so outside production any finding from a profile pack blocks
    while the profiles regulate any category. This over-blocks only outside production.
  - Streams hold back `streaming.windowChars` (at least 128) and act only on findings that start in the text being
    released. Tool-call arguments are held until complete and inspected whole. Failover happens only before the first
    event reaches the agent. A blocked stream ends with an error event and `[DONE]`, and is audited as a denial.
  - Without reported usage the gateway charges the input estimate plus the output it counted, never zero.
  - `GuardrailContextV1` gained `Hook` and `Model` (additive).
  - Content capture (decision 8) was built in slice 5; see below.
- **Slice 4 (built).** LG-04 budgets in PostgreSQL (`LlmGateway.Budgets`), PL-03 rate ceilings and alerts. Details:
  - Counters are keyed by agent, persona (`*` for the agent-wide budget), measure and calendar window. A reservation
    is one transaction of conditional updates taken in key order; settlement replaces it with the reported usage and
    appends a ledger row (agent, persona, model, binding, tokens, cost, trace and response ids) for every call that
    reached a provider. The schema (`Budgets:Schema`, default `llm_gateway`) is created on first use.
  - A call refused before any provider was called releases its reservation; one that reached a provider without
    reported usage is charged its input estimate.
  - PL-03 counts requests and worst-case tokens in the shared Redis limiter, which gained a weighted acquire. A
    contract's agent-wide ceiling replaces the request default, and a throttled agent gets `throttleFactor` of both.
  - Alerts: threshold crossings (`budget_80`, `budget_100`) and refusals (`budget_exhausted`) are `warn`; guardrail
    blocks are `critical`. They use the agent's route for that severity, through the sponsor-alert code that moved to
    `Platform.Alerts`.
- **Slice 5 (built).** The `anthropic` adapter, embeddings, standalone files, the admin plane, content capture,
  deployment, detections and the runbook. Details:
  - `anthropic` maps to Messages (system lifted, `tool_use` / `tool_result` blocks, cache reads as cached input) for
    completions and streams. It has no embeddings, so they are refused for its bindings.
  - Standalone: the ADR-0011 policy file compiler moved to `Platform.Policy.Client`; agents may list `models` (key,
    versions, data classes), `riskTier`, `budgets` and `escalation`. The key file holds SHA-256 hashes only, each with a
    principal, environment and an expiry at most 90 days out. The controls report warns that this runs without
    governance.
  - Admin plane: `GET /admin/v1/controls` and `GET /admin/v1/bindings` (never credentials) on `Admin:Port`, for the
    admin role with MFA (SP-07, no audit mode). `--validate-controls` also loads the provider bindings. The admin
    endpoints match only requests received on the `Admin:Port` listener, never by the Host header (security audit).
  - Content capture (decision 8): profiles gained `contentCapture` (HIPAA, PCI DSS and GLBA forbid it), projected
    as `ComplianceSettingsDto.ContentCaptureForbidden`. Capture needs at least one grant, all allowing it. If the
    redaction cannot run, nothing is captured.
  - Operations: `deploy/docker/llm-gateway.Dockerfile`, `deploy/helm/values/llm-gateway.yaml` (CI builds, signs,
    SBOM-attests and lints it), the ADX schema's `llm.request` columns, DET-007 to DET-011 with the OCSF mapping, and
    [docs/runbooks/llm-gateway.md](../runbooks/llm-gateway.md).
  - A refused virtual key is audited by its fingerprint (DET-007), and violation keys are `hook:source/kind`.

## Resolved questions

Settled with the project owner on 2026-11-06. Each records the decision and its reason.

1. **Control IDs.** *Decision:* the `PL-` IDs are final, stack-level control IDs. LG-04 and LG-06 keep their
   existing IDs.
   *Reason:* control IDs are the keys of the controls file and of exceptions, so fixing them now means adopters'
   files never need a rename.
2. **Inbound API surface for v1.** *Decision:* OpenAI-compatible Chat Completions and Embeddings only. Anthropic
   Messages is the first addition.
   *Reason:* nearly every agent SDK and self-hosted model server speaks the OpenAI shape. Each extra inbound shape is
   another parser the guardrail must cover completely, and the outbound `anthropic` adapter already reaches Anthropic
   models.
3. **Calls without a subject token**. *Decision:* allowed as the `system` persona, limited to
   models and budgets the contract grants that persona. Any regulated-category finding blocks.
   *Reason:* many LLM calls are autonomous, such as summarising or classifying. Requiring a fake service subject adds a
   credential without adding assurance, and the regulated-finding block keeps person-scoped data out of autonomous
   calls.
4. **Virtual keys at high tiers (PL-02).** *Decision:* refused from tier 3 up.
   *Reason:* a bearer key lives up to 90 days and can be replayed from anywhere, while a workload token lives minutes.
   High tiers reach regulated data or act on systems of record.
5. **Content-capture rule.** *Decision:* derived from the grants: capture only when every enforceable grant allows it.
   No contract-level flag.
   *Reason:* it needs no new registry field or approval path, and it is the conservative reading. Prompts can carry
   anything any tool returned.
6. **Egress to providers.** *Decision:* an egress gateway or an FQDN-aware CNI is a documented deployment
   prerequisite. The chart ships no proxy.
   *Reason:* plain `NetworkPolicy` cannot name hosts, and a built-in proxy would be a second component to secure and
   patch. Adopters already run one of the two.
7. **Who owns model prices.** *Decision:* the gateway's `providers.yaml`, reviewed in the pipeline.
   *Reason:* prices belong to a provider deployment and its commercial terms. The same catalog model can cost
   different amounts on two bindings. The registry stays the system of record for whether a model may be used, not
   what it costs.
8. **Budget store.** *Decision:* PostgreSQL for budgets and Redis for per-minute rate limits.
   *Reason:* a monthly spend counter must survive restarts and evictions, or it fails open. A few milliseconds is
   negligible against model latency.
9. **Cross-model failover.** *Decision:* off. Failover happens only between bindings of the same model and version.
   *Reason:* a different model has its own allowlist entry, data classes and evaluation. Silent fallback would bypass
   those.
10. **Data class checked against detections (PL-07).** *Decision:* adopted, with `packCategories` in the profiles, at
    `enforce`.
    *Reason:* it is the only control that catches data the agent brings from outside its grants, and it uses detectors
    that already run.

## Requirement mapping (2026-11-07)

Each LLM gateway requirement, with the control or the feature that meets it.

| Row | State | Where |
|---|---|---|
| LG-F01 | Met, with a deviation | One OpenAI-compatible endpoint (`/v1/chat/completions`, `/v1/embeddings`, `/v1/models`). Native pass-through is deliberately not offered (resolved question 2): every request is parsed and inspected, and a capability without a mapping is refused (PL-08). |
| LG-F02 | Met | Virtual keys (EB-01), budgets per agent and persona (LG-04), rate ceilings per agent and per persona (PL-03) |
| LG-F03 | Met | Bindings reload live within `ConfigReloadInterval`; the chart does not roll pods for `providers.yaml` (`configFiles.liveReload`) |
| LG-F04 | Met | `openai-compatible` adapter (Azure OpenAI, Azure AI Foundry) and the `anthropic` adapter; a vendor is usable only once the catalog records its agreement (LG-02) |
| LG-F05 | Met, with a deviation | Streaming, tool calling and structured outputs pass through. Multimodal input is refused unless the guardrail can inspect it (PL-06). |
| LG-F06 | Met | Usage ledger per agent, persona and model with cost; `llm_gateway.cost` metric; the use case is the agent's business theme in the registry |
| LG-F07 (SHOULD) | Not built | Response caching would persist completions; left out. If added, PHI-class requests are never cached. |
| LG-F08 | Met | `providers.yaml`, the controls file and the registry model catalog, all applied by pipeline |
| LG-I01 | Met | Keys are issued only by the registry (onboarding or `IdentityAdmin`); the gateway has no way to create one |
| LG-I02, LG-03 | Met | PL-04 and PL-05 on both paths; unknown request fields are refused, so a bypass flag cannot be expressed |
| LG-I03 | Met | OTLP traces and metrics; JSON logs with trace and span ids (ADR-0018) |
| LG-I04, LG-01 | Deployment prerequisite | Private endpoints and network egress blocking (resolved question 6); the gateway is the only allowed egress |
| LG-O01, LG-N02, LG-N03 | Deployment | Several replicas, PDB and rolling updates in the chart; availability and scaling are proven by load test |
| LG-O02 | Met | [Runbook](../runbooks/llm-gateway.md); DevOps sign-off is a process step |
| LG-O03 | Met | A model is a catalog entry plus a binding: configuration through the approval pipeline |
| LG-O04 | Met | [Supply chain](../operations/supply-chain.md): license gate, SBOM; the named support owner is a process step |
| LG-N01 (SHOULD) | Met | p99 1.61 ms at 300 calls/s with inspection ([evidence](../evidence/llm-gateway-latency.md)) |
| LG-N04 | Deployment | Region choice of the deployment |
| LG-A01, LG-A02 | Adoption | Agent migration and the Portal launch decision |
| EB-01 | Met | Keys bound 1:1 to an identity, individually revocable (ADR-0016) |
| LG-02 | Met | The allowlist holds only models with a recorded agreement, and only bindings that call the approved provider model are used |
| LG-04 | Met | PL-03 and LG-04, EP-01 throttle and suspend, sponsor and escalation alerts |
| LG-05 | Met | PL-04 and PL-05 redaction, content-free audit, governed capture (decision 8), masked logs (ADR-0018) |
| LG-06 | Met | Version pinned and recorded per request; DET-012 for silent provider changes |
| LG-07 | Met | The enforcement store shared with the MCP gateway (EP-01, CT-03) |
| LG-08 | Met | SP-07 on the admin plane; provider keys and the budget store's credentials come from the secret store |
| LG-09 (SHOULD) | Met | The catalog records retention and training opt-out evidence (ADR-0016) |
