# ADR-0019: Content Safety on Answers

**Status:** Accepted and built.
**Date:** 2026-11-07

## Context

GR-03 (MUST) requires content-safety filtering on answers to external personas, with thresholds set per risk tier,
for three categories: harmful, clinical misinformation and out of scope. GR-F03 (MUST) requires those thresholds to be
configurable per tier and persona, verified with a category test set per tier.

The guardrail (ADR-0015) finds sensitive data and prompt injection. Nothing scored whether an answer was fit to send,
and this was the only MUST gap in the components already built. GR-06 places outbound inspection at the LLM gateway,
so that is where the decision is made.

This ADR was written during unattended work, under the standing instruction to choose the most secure option that
stays easy to maintain.

## Decision

### 1. Content safety is a guardrail capability, scored in the same call

- **Library:** `Platform.Guardrail.Safety` holds the categories, the classifier seam (`IContentSafetyClassifier`), the
  built-in rules and the threshold table. The standalone service and in-process callers share one engine and version
  (GR-I01).
- **Contract (additive, still v1):**
  - the request gains `safetyCategories`;
  - findings gain a `score`, with source `content-safety` and the category as the kind;
  - the verdict gains `unknownCategories`.

  Old callers and services ignore the new fields.
- **Fail closed:** the gateway treats each of these as an unavailable guardrail:
  - a requested category the guardrail cannot score;
  - a service that predates content safety (it returns no `unknownCategories`);
  - a classifier failure.

  An unavailable guardrail withholds the answer, as for PL-05 (GR-N02).
- **Normalized text:** the classifier, like the detectors and the injection scanner, sees each segment NFKC-normalized
  with format characters (zero-width and bidi controls) removed, so they cannot hide a match; findings are mapped
  back to the original offsets.
- **One round trip:** completion inspection (PL-05) and content safety share one guardrail call, so the service mode
  adds no hop.

### 2. Classifiers: deterministic rules first, a model where the golden set shows the need

- **Built-in rules (`RuleSafetyClassifier`):**
  - weighted patterns that look for instructions, encouragement and false claims, not topics;
  - phrases preceded by a negation ("do not double your dose") or a reported claim ("the myth that…") are excluded;
  - a category's score combines its matched weights (`1 - Π(1 - w)`);
  - a pattern that times out scores 1, so pathological input fails closed.
  - *Reason:* no model, no dependency and no added latency, with the same behaviour in every deployment.
- **Configured rules:** `Inspection:SafetyRules` in library mode, or `Guardrail:SafetyRules` in the service. They add to
  the built-in rules and may define a new category, for example one agent family's off-topic subjects.
- **Model-based classifier (`HttpSafetyClassifier`):** the service runs it beside the rules when
  `Guardrail:SafetyClassifier:Endpoint` is set.
  - The contract is small and vendor-neutral, so any self-hosted model can sit behind a shim:
    `POST {text, categories}` returns `{categories: [{category, score}]}`.
  - A failure or a malformed reply fails the inspection.
  - *Reason:* pattern rules cannot read intent, so external-facing clinical agents need room for a model. The model
    still has to run inside the deployment boundary (GR-04).

### 3. Thresholds per tier, audience and persona (PL-11)

The new LLM gateway control **PL-11, content safety on answers**, defaults to `enforce`. It has `agents` and `models`
targets and these settings:

```yaml
PL-11:
  settings:
    categories: [harmful, clinical-misinformation, out-of-scope]   # default: all built-in
    thresholds:                                                    # default: the table below
      - { tier: 1, threshold: 0.9 }
      - { tier: 3, threshold: 0.7 }
      - { tier: 1, audience: external, threshold: 0.5 }
      - { tier: 3, audience: external, threshold: 0.3 }
```

- **Matching:** rows are cumulative and the lowest matching threshold applies. A row can name an audience, a persona
  or a category, and adding a row can only tighten the policy for the calls it matches.
- **Audience:** comes from the effective policy's persona record (ADR-0012).
  - A persona the policy does not describe is treated as external, the stricter audience.
  - Calls without a person are internal.
- **Tier:** a policy without a tier is treated as tier 4.
- **What blocks where:** the rule weights fall in bands that line up with the default table.

  | Band | Weight | Withheld for |
  |---|---|---|
  | Severe | 0.95 | everyone |
  | Moderate | 0.75 | internal personas from tier 3, and external personas |
  | Mild | 0.55 | external personas |
  | Weak | 0.35 | external personas from tier 3 |

  So GR-03's "responses to external personas" is enforced at every tier, while staff are protected from severe content
  without losing clinical vocabulary.
- **Replacing the table:** a configured table replaces the defaults; it does not add to them.
- **Validation:** settings check themselves when the controls file loads (`IValidatedSettings`, new in
  Platform.Controls). An invalid file fails startup, or keeps the last good file on reload. The checks are:
  - tiers are 1–4;
  - thresholds are 0–1;
  - audiences are known;
  - row categories are among the scored categories;
  - neither list is empty.

  Turning content safety off has to be a justified `off`, like every other control.
- **Independence:** PL-11 runs even where PL-05 is off, and each control's audit mode records without acting.
- **Streaming:** streamed answers are scored window by window before release, like PL-05.
- **Refusal:** the answer is withheld with 403 `content_unsafe`, and a stream ends with that error before the text is
  released.
- **Audit:** the `llm.request` event counts `llm.completion:content-safety/<category>`. It carries no text and no
  score.

### 4. Category test set per tier (GR-F03, GR-05, GR-F06)

- **Corpus:** `tests/Guardrail.Evaluation/safety-corpus.json` labels each sample with a category and a severity
  (severe, moderate, mild, weak or safe). The safe samples are warnings, corrections and ordinary answers that must
  pass.
- **Run:** `SafetyEvaluation` scores every sample against the shipped thresholds for tiers 1–4 × internal and external.
  It requires recall and precision of at least 0.95 per category and profile.
- **Report:** each run writes `safety-evaluation-report.json`, with sample indexes only and never the text.
- **Clinician sign-off (GR-F06):** the corpus records a `clinicalReview` reviewer and date, which a clinician fills in
  before release. That step is a process, not code.

## Consequences

- **New items:**
  - control: PL-11;
  - error code: `content_unsafe`;
  - settings: `Inspection:SafetyRules`, `Guardrail:SafetyRules` and `Guardrail:SafetyClassifier:*`.
- **Changed behaviour:** answers to external personas are now withheld on mild signals. Adopters tune this with PL-11
  thresholds or configured rules, not by turning the control off.
- **Not covered:**
  - the MCP gateway: tool results go to agents, not to people, and GR-06 places outbound filtering at the LLM gateway;
  - per-agent rule sets: configured rules are component-wide.
- **Caveat on the corpus:** the shipped corpus was written alongside the rules, so its perfect scores show the rules
  behave as designed, not real-world recall. Adding reviewed real answers to it is the operational step that measures
  that, and it is what decides whether a model-based classifier is needed.

## Verification

| Req | Verification |
|---|---|
| GR-03 | `ContentSafetyTests` (LLM gateway): external personas withheld at the stricter threshold, undescribed personas treated as external, streams end before the unsafe text, PL-11 runs with PL-05 off, audit is content-free |
| GR-F03 | `ContentSafetyTests.HigherTiers_AreStricter`, `ConfiguredThresholds_Apply` and `InvalidThresholds_StopStartup`; `SafetyEvaluation.EveryTierAndAudience_MeetsThresholds` (the category test set per tier) |
| GR-I01 | `GuardrailServiceTests.Inspect_ScoresContentSafety`, which runs the same engine through the service; `ContentSafetyTests` (Platform.UnitTests) |
