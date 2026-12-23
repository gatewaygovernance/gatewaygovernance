# ADR-0016: Registry Prerequisites for the LLM Gateway and Agent Runtime

**Status:** Accepted for build. Decision 8 is used by [ADR-0021](0021-agent-sdk.md): the shipped policy approves one agent SDK.
**Date:** 2026-11-06

## Context

The LLM Gateway, the agent SDKs and the control plane should consume several registry capabilities, rather than building copies of their own. This ADR settles them
together. It was written during unattended work, under the standing instruction to choose the most secure option that
stays easy to maintain. Each decision states its reason.

## Decision

### 1. Contract grants carry a content-capture flag (OB-S01)

A grant may set `captureContent: true`, which allows telemetry to record that capability's arguments and results. It
defaults to false.

- **Who can change it:** the flag is part of the contract terms, so it changes only through the contract workflow,
  with its separation-of-duties review and approval. No setting outside the contract can turn it on.
- **Regulated data:** a grant over a capability that touches regulated data may never set it
  (`contract.capture_regulated`).
  - *Reason:* content capture is the main way regulated data leaks into broadly readable telemetry. An outright refusal
    is simpler to reason about than a per-environment exception.
- **Policy:** the effective policy carries the flag per grant. Gateways keep content out of telemetry unless it is set.

### 2. Agents record their latest evaluation (EV-I04, EV-O01)

`POST /v1/agents/{id}/evaluations` records an evaluation result: suite, score (0–1), dataset, dataset owner,
evaluated-at and an evidence link.

- **Who:** the pipeline, or an editor.
- **Where it shows:** the latest result appears on the agent and in the sponsor view.
- **Recertification:** an approver sees the latest score and its age.
- **Not a gate:** the score does not block lifecycle changes yet.
  - *Reason:* thresholds belong to each regime and each agent type. Making the score a gate is left to profiles once
    real distributions exist.

### 3. Escalation paths per agent (CP-O04, CP-O05)

Each agent may declare escalation routes, each with a severity, a receiving role, a channel and an acknowledgement SLA
in minutes. The sponsor is always the fallback.

- **Dead paths:** the lifecycle sweep reports an agent with no active route for `critical`.
  - *Reason:* an alert that reaches nobody is worse than none, because everyone assumes it was handled.
- **Sponsor alerts:** gateway sponsor alerts carry the agent's route for their severity, so the alerting system
  delivers to the right place.

### 4. Delegation check (AR-F08)

`GET /v1/gateway/delegations/{caller}/{callee}` lets a gateway or orchestrator runtime ask whether one agent may call
another. The answer is allowed only when:

- both agents are active;
- both identities are active; and
- the caller is not the callee.

Anything unknown is refused. The answer is cacheable for the gateway's policy TTL.
*Reason:* a retired or suspended agent must not be reachable through an orchestrator after it is refused directly.

### 5. Model catalog and routing allowlist (LG-02, LG-06, LG-09)

`Model` is a new registry record for an approved model. It holds:

- the vendor and model id;
- the versions;
- the data classes it may receive;
- retention days;
- training opt-out, with an evidence link;
- a status: `approved`, `restricted` or `retired`.

How it is used:

- **Data classes:** a model may receive a data class only when its vendor holds the agreements that class's category
  requires. This is the same rule that applies to agent vendors, so the model and the agent cannot disagree.
- **Routing allowlist:** `GET /v1/gateway/models/allowlist/{principal}` returns the models the agent may use. That is
  the models the agent declares, approved, and covering every data class the agent's grants reach.
- **Config-as-code:** models are owned configuration, written by the pipeline (MG-08) from `config/models/*.yaml`.

### 6. Budgets in contracts (LG-02, LG-04)

Contract terms may set budgets, for the whole agent or per persona:

- tokens per day;
- spend per month, in a stated currency.

The effective policy carries them. Budgets change only through the contract workflow, like rate ceilings.

### 7. Gateway credentials (virtual keys) bound to identities (EB-01, LG-I01)

The registry issues gateway credentials. Each is bound to exactly one agent identity and environment.

- **Issue:** `POST /v1/agents/{id}/identities/{environment}/credentials`, by an `IdentityAdmin`.
- **Revoke:** `.../credentials/{credentialId}/revocation`.
- **The secret:** a random 256-bit value, shown once. The registry stores only its SHA-256 hash, the last four
  characters and an expiry, which is at most 90 days and defaults to 30.
- **Validation:** `POST /v1/gateway/credentials/introspection` (Gateway role) returns the bound principal and its state
  for a presented key. Revoked, expired, and keys bound to identities that are not active, all introspect as inactive.
- **Lifecycle:** retirement and identity disablement revoke every key, through the same revocation path as identities.
- *Reason:* opaque keys stored only as hashes, introspected per call and cached briefly, are vendor neutral and
  revocable at once. They stay bound to the registry identity, so a key cannot outlive its agent.

### 8. Agent runtime attestation (AR-F01, AR-O01, AR-A01)

Agents declare their runtime stack (SDK, version, framework), mirroring servers (ADR-0013).

- **Policy:** the approved-stack policy gains an `agentSdks` list. The same results apply: conforming, legacy and
  non-conforming.
- **Control:** a new registry control, AR-01, enforces the stack. It starts in audit mode, and activation refuses a
  non-conforming agent once AR-01 is enforced.
- *Reason:* reusing the policy file and its evaluator keeps one place to review approved stacks.

### 9. The versioned prompt store stays out of the registry (CP-F02, CP-03, MS-I08)

The control plane will own the versioned prompt store. The registry keeps the approvals: a prompt version becomes
usable for an agent only through the contract workflow, as a granted capability with a pinned hash, like MCP prompts
today.

*Reason:* prompt content changes often and is large, while the registry is the system of record for who may use what.
Storing content in the registry would make it the bottleneck for prompt iteration without adding control, because
approval is already contract-bound.

## Consequences

- **What the LLM Gateway consumes:** models, budgets, keys, content capture and the delegation check, all from the
  registry. It builds none of them itself.
- **New configuration:**
  - `config/models/`;
  - the `agentSdks` list in `config/approved-stack.yaml`;
  - the AR-01 control.
- **Build order, in four slices:**
  1. Content capture, evaluations, escalation routes and the delegation check.
  2. The model catalog, the allowlist and budgets.
  3. Gateway credentials.
  4. Agent runtime attestation.

## Implementation status

**Slice 1 (2026-11-06)** is built:

- **Content capture:** `ContractGrant.CaptureContent` is validated against regulated data, carried in
  `PolicyGrantDto.CaptureContent`, and supported by the ConfigApplier.
- **Evaluations:** `AgentEvaluation` records, served at `POST` and `GET /v1/agents/{id}/evaluations` (`ConfigWrite`).
  The latest score and date appear in the sponsor view and the recertification campaign.
- **Escalation routes:** agents carry `escalation` routes (validated, one per severity). The lifecycle sweep reports
  `deadEscalationPaths`: active agents whose sponsor left and that have no `critical` route.
- **Delegation:** `GET /v1/gateway/delegations/{callerPrincipal}/{calleeKey}` returns a `DelegationDecision`.
- **Migration** `RuntimePrerequisites`.
- **Sponsor alert routing** (follow-up, 2026-11-06): routes are carried in `EffectivePolicyDto.Escalation`, and every
  gateway `SponsorAlert` has a `severity` and the agent's `route` for it (`null` routes to the sponsor). Blocks,
  auto-suspension and break-glass use are `critical`; rate breaches and flagged or redacted results are `warn`.

**Slice 2 (2026-11-06)** is built:

- **Model catalog:** `AiModel` records, served at `GET` and `PUT /v1/models/{key}` (`ConfigWrite`), and applied from
  `config/models/*.yaml` by the ConfigApplier, which resolves the vendor by name. A model's data classes need the
  vendor's agreements to be in force (`model.agreement_missing`).
- **Routing allowlist:** `GET /v1/gateway/models/allowlist/{principalId}` lists the approved models the agent declares
  that cover every data class of its enforceable grants. Vendor agreements are re-checked at request time, and a
  non-active agent or identity gets an empty list.
- **Budgets:** contract terms carry `budgets` (agent-wide or per granted persona; tokens per day, or spend per month
  with an ISO 4217 currency). The effective policy carries them as `PolicyBudgetDto`, and the ConfigApplier supports
  them.
- **Migration** `ModelCatalogBudgets`.

**Slice 3 (2026-11-06)** is built:

- **Keys:** `GatewayCredential` records each hold an `mcpk_`-prefixed key with 256 random bits, of which only the
  SHA-256 hash (unique-indexed) and the last four characters are stored.
- **Issue and revoke:** `POST /v1/agents/{id}/identities/{environment}/credentials` (`IdentityAdmin`) issues a key and
  returns it once. Keys last 1–90 days, 30 by default. `.../{credentialId}/revocation` revokes one, and a `GET` lists
  keys without their secrets.
- **Introspection:** `POST /v1/gateway/credentials/introspection` returns only `active: false` for an unknown, revoked
  or expired key, and for a key whose agent or identity is not active. Otherwise it returns the agent, principal,
  environment and expiry.
- **Retirement** revokes every key of the agent. Issuing and revoking a key are lifecycle events (`credential.issued`,
  `credential.revoked`).
- **Migration** `GatewayCredentials`.
- **Not yet built:** consuming introspection on the gateway side, which belongs to the LLM gateway, the first consumer
  of these keys.

**Slice 4 (2026-11-06)** is built:

- **Runtime declaration:** agents declare a `runtime` (the same stack shape as servers, with the agent framework in the
  scaffold field).
- **Policy:** `config/approved-stack.yaml` lists `agentSdks`, and `ApprovedStackPolicy.EvaluateAgent` judges runtimes
  against them, without the scaffold rule.
- **Control AR-01** (audit by default, overridable per agent) refuses activation of a non-conforming runtime once it is
  enforced. A protocol revision the gateways cannot negotiate is always refused.
- **Report:** `GET /v1/reports/agent-runtime-conformance`.
- **Migration** `AgentRuntime`.
