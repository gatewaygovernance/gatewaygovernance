# ADR-0015: Guardrail Component

**Status:** Accepted for build.
**Date:** 2026-11-06

## Context

This decision covers GR-I01, GR-F01, GR-F04, GR-06, GR-F05, GR-F06,
GR-05, GR-O02, GR-I02 and GR-N02. It must land before the LLM Gateway, because both gateways have to inspect content
with the same code at the same version. Today:

- **Code location:** detector packs, the custom-pack loader and redaction live inside `Gateway.Inspection`, bound to
  the MCP gateway's options. The prompt-injection scanner is already shared, in `Platform.Security`.
- **External guardrail:** `GuardrailInspectionHook` posts to an external guardrail on a provisional contract. No
  guardrail service exists in this repository.
- **Detectors:** there are no detectors for NPI, prescription or claim numbers, and no way to plug in entity
  recognition for names and addresses.
- **Policy:** the inspection mode comes from the profile and the tool, with the stricter winning. Nothing keys it by
  persona or risk tier, and there is no governed way to suppress a false positive.
- **Evaluation:** `detector-corpus.json` exists, but nothing measures recall or precision against thresholds.
- **Audit:** guardrail decisions appear only as an inspection outcome on the request event.

This ADR was written during unattended work, under the standing instruction to choose the most secure option that
stays easy to maintain.

## Decision

### 1. One guardrail library, two ways to run it (GR-I01)

- **The library.** A new `Platform.Guardrail` library holds:
  - the detector packs, the pack catalog and the configured custom packs;
  - entity recognition behind `IEntityRecognizer`;
  - a versioned contract, `GuardrailRequestV1` and `GuardrailVerdictV1`.

  It depends on no gateway project.
- **Library mode** (the default): the MCP gateway's inspection hooks call the library in process.
  - *Reason:* no network hop on the hot path, and a gateway deployed alone needs no extra service.
- **Service mode:** a new `Guardrail.Api` host serves `POST /v1/inspect` over the same library.
  - The existing external-guardrail hook speaks the v1 contract.
  - An adopter who wants one central guardrail deploys the service and points `Inspection:Guardrail:Endpoint` at it.
- **Versioning:** the contract version is in the path and the type name. A breaking change adds `/v2` beside `/v1`, so
  both gateways can move independently.
- **Failure (GR-N02):** a guardrail that is unreachable, slow or malformed is a finding in the configured mode, so
  block mode fails closed. This is unchanged.

### 2. Detectors (GR-F01)

- **Healthcare identifiers:** a `health-identifiers` pack adds three detectors:
  - NPI: 10 digits, valid under Luhn with the `80840` prefix;
  - prescription numbers next to their label;
  - claim numbers next to their label.

  Packs stay named for the data they find, and profiles decide whether they run (ADR-0005).
- **Entity recognition:** `IEntityRecognizer` is optional. The built-in implementation finds nothing, so no extra
  dependency is needed. A Presidio adapter (`EntityRecognition:Presidio:Endpoint`) is provided and off by default.
  - *Reason:* NER brings a model and a service. Adopters who need names and addresses opt in, and everyone else keeps
    deterministic pattern matching.

### 3. Inspection policy per persona and tier (GR-F04, GR-06)

A gateway policy setting (`Inspection:Policy`) gives a minimum inspection mode per risk tier, optionally narrowed to a
persona:

```yaml
inspection:
  policy:
    - { tier: 3, mode: redact }
    - { tier: 4, mode: block }
    - { tier: 2, persona: member, mode: redact }
```

- **The effective mode** is the strictest of the profile default, the tool override and every matching policy row.
  An agent or tool can only raise it.
- **Validation:** a higher tier may not have a looser mode for the same persona.
- **The tier** comes from the effective policy's `RiskTier` (ADR-0012).

### 4. Suppressions are governed (GR-F05)

A suppression drops one finding kind for one scope: a server, or a server and tool. Each has an `owner`, a `reason` and
an `expires` date.

- **Expiry:** an expired suppression is ignored and reported at startup and in the controls report.
- **Limit:** a suppression may not run longer than 180 days.
- **Scope:** suppressions never apply to `block`-mode prompt-injection findings.
- *Reason:* a permanent, ownerless suppression is how detection silently decays.

### 5. Golden-set evaluation in CI (GR-F06, GR-05, GR-O02)

`tests/Guardrail.Evaluation` runs the library over the labelled corpus.

- **Measurement:** it reports recall and precision per entity type.
- **Thresholds:** recall ≥ 0.95 and precision ≥ 0.90 per type, set in `evaluation-thresholds.json`. The test fails
  below them.
- **Report:** each run writes a false-positive and false-negative report (kinds and positions, never the text) for the
  release notes.

### 6. Guardrail decisions are audit events (GR-I02)

Any inspection that finds something emits its own audit event, of type `guardrail.decision`, carrying:

- the trace id;
- the hook;
- the finding kinds and counts;
- the action taken.

It is content-free, like every audit event.

## Consequences

- The LLM Gateway can reuse the library or the service without copying detector code.
- New configuration: `Inspection:Policy`, `Inspection:Suppressions`, and `EntityRecognition:*`.
- New deployable: `Guardrail.Api`, which is optional.
- **Build order, in three slices:**
  1. The library extraction, the new detectors and the evaluation.
  2. The service host, the v1 contract in the gateway hook, and guardrail audit events.
  3. The persona and tier policy, and suppressions.

## Implementation status

**Slice 1 (2026-11-06)** is built:

- **Library:** `Platform.Guardrail` holds the detector packs, the checksums and the `DetectorCatalog`, which now takes
  `CustomPack` records instead of gateway options. `Gateway.Inspection` builds the catalog from
  `InspectionOptions.DetectorCatalog()`.
- **Detectors:** a `health-identifiers` pack (NPI, rx-number, claim-number), mapped in the HIPAA profile at `block`.
- **Evaluation:** `tests/Guardrail.Evaluation` scores the shared corpus per kind against `evaluation-thresholds.json`
  and writes `evaluation-report.json` (indexes and kinds only).
- **Not yet built:**
  - the `IEntityRecognizer` seam and the Presidio adapter, now planned for slice 2;
  - the service host, the v1 contract and guardrail audit events (slice 2);
  - the persona and tier policy, and suppressions (slice 3).

**Slice 2 (2026-11-06)** is built:

- **Contract and engine:** `Platform.Guardrail.Contract` holds the v1 types (`GuardrailRequestV1`, `GuardrailVerdictV1`).
  `GuardrailEngine` runs the requested packs (or the service defaults), prompt-injection scanning and entity
  recognition, and gives each finding its configured action (default `block`).
- **Entity recognition:** `IEntityRecognizer`, with `NoEntityRecognizer` as the default and a
  `PresidioEntityRecognizer` (`Guardrail:PresidioEndpoint`).
- **Service:** `Guardrail.Api` serves `POST /v1/inspect` behind JWT bearer and the `Guardrail.Inspect` role, plus
  `/healthz` and `/readyz`. It ships with `deploy/docker/guardrail.Dockerfile` and `deploy/helm/values/guardrail.yaml`.
- **Gateway hook:** `GuardrailInspectionHook` speaks v1, and treats unknown packs or a malformed reply as
  guardrail-unavailable.
- **Audit:** a call whose inspection found anything also emits a `guardrail.decision` audit event. It goes to the audit
  and SIEM sinks, with the inspection outcome as its decision and the finding keys as its reason.

**Slice 3 (2026-11-06)** is built:

- **Inspection policy:** `Inspection:Policy` rows (tier, optional persona, mode) are cumulative over tiers. The
  strictest matching row raises the per-tool mode, using the agent's `RiskTier` from the effective policy, so it applies
  to every detector finding that is not covered by the grant.
- **Suppressions:** `Inspection:Suppressions` (id, kind, server, optional tool, owner, reason, expires) clear the
  violations they cover while active. They never clear a block-mode prompt-injection finding.
- **Validation:** `InspectionPolicyValidator` fails startup on a tier outside 1–4, an incomplete suppression, or one
  that runs more than 180 days.
- **Expiry reporting** (follow-up, 2026-11-06): `SuppressionExpiryWarnings` adds a warning for each suppression that
  has expired or expires within 14 days to the effective-controls report (logged at startup) and to the
  `--validate-controls` output. Components contribute such warnings through `IControlsWarningSource`.

**Content safety (2026-11-07)** is added to the library and the v1 contract (additive fields) by
[ADR-0019](0019-content-safety.md).
