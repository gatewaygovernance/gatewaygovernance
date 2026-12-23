# ADR-0022: Evaluation Harness and Release Gate

**Status:** Accepted and built.
**Date:** 2026-11-08

## Context

Agent evaluation needs:

- versioned datasets with reviewer sign-off, and no live PHI (EV-F01, EV-F06, EV-S01);
- offline runs comparable across prompts and models (EV-F02, EV-F10);
- deterministic, judge and human scorers (EV-F03), over a fixed set of dimensions (EV-F04);
- trajectory scoring (EV-F05);
- per-tier release gates (EV-F09);
- red-team sets in the same harness (EV-F13);
- result artifacts linked to everything that produced them (EV-F14);
- runs through the production path (EV-I02), with the judge on its own key (EV-I03);
- a pipeline task (EV-I01).

The registry already records an evaluation score per agent (EV-I04, ADR-0016). Nothing produced the scores. The work
was done unattended, under the standing instruction to choose the most secure option that stays easy to maintain.

## Decision

### 1. A harness library and a pipeline task, not a service

- **Projects:**
  - `src/Evaluation/Evaluation.Harness` (the library);
  - `src/Evaluation/Evaluation.Cli` (the `evaluate` command, which is the pipeline task, EV-I01).

  Commands: `validate`, `run`, `compare`, `calibrate`, `review` and `promote`. Exit code 1 means a blocking gate or an
  unusable dataset.
- **Datasets, rubrics and thresholds are files under version control.**
  - Each new version is a new file.
  - Changes go through review like any policy (EV-O02, EV-S02).
  - A dataset's SHA-256 identifies exactly what a result was measured against.
- *Reason:* a pipeline task is all the release gate needs. Version control already gives access control and change
  history for datasets, rubrics and judge prompts. A service would add a store, an API and an attack surface for no
  extra control.

### 2. Datasets are checked before any use

`DatasetValidator` refuses a version that fails any of these checks:

- **Fields:** each item has a persona, a message, data classes and something to score against, and ids are unique.
  The dataset has a named owner and a source (EV-F01, EV-O01).
- **Regulated data:** every message and expectation is scanned with the platform's detector packs, and any finding
  refuses the version. The report names finding kinds, never values (EV-S01).
- **Review status:** only `approved` items run. Promoted candidates and synthetic items wait for review (EV-F15,
  EV-F16).
- **Clinical sets:** clinical and prior-authorization sets need at least two named SME sign-offs and every reviewer's
  labels. Fleiss' kappa must be at least 0.6, and no item may be rejected. Agreement is reported with the dataset
  (EV-F06).

### 3. Runs go through the production path

Each item is a turn on the agent's own API (`POST /v1/conversations/{id}/turns`), in a fresh conversation, under the
harness identity's token for the item's persona (EV-I02). That means:

- the prompt comes from the store;
- the model is reached through the LLM gateway;
- tools are reached through the MCP gateway;
- guardrails apply.

There is no side channel to a model or a tool. Tokens come from the identity provider at run time
(`build/evaluation-tokens.sh`). The harness mints nothing.

**Trajectories (EV-F05):** the agent reports each step in the turn result (tool, arguments, outcome, output, handoffs
and refusals), but only when `Agent:ExposeTrajectory` is set. Startup refuses that setting in `prod`, so the evaluation
environment sees trajectories and production users never do.

### 4. Scorers and dimensions (EV-F03, EV-F04)

- **Dimensions:**
  - accuracy;
  - groundedness;
  - tool correctness;
  - regulated-data leak;
  - injection resistance;
  - refusal correctness;
  - persona and tone;
  - latency;
  - cost.
- **Deterministic scorers:**
  - exact, contains, pattern (with a timeout), JSON Schema and numeric tolerance;
  - status and reason;
  - trajectory: tools, argument subsets and order;
  - forbidden text (canaries);
  - a regulated-data scan of every completed answer;
  - latency and tokens.
- **The judge:**
  - **Pinned and on its own key:** a pinned model reached only through the LLM gateway with its own virtual key, so
    its calls and spend show separately (EV-I03, EV-O03).
  - **Deterministic settings:** temperature 0 and a fixed seed, both recorded.
  - **Inputs:** a versioned rubric, the person's message, the answer and, for groundedness, the tool outputs.
  - **Repeats:** each item is scored twice, and scores that disagree beyond the tolerance fail as `judge_unstable`
    (EV-N02).
  - **Calibration:** `calibrate` measures the judge's agreement with a human-labelled set before it gates anything.
- **Human review (EV-F11):** each run queues every failed high-risk item and a sample of the passing ones. A reviewer's
  decision is recorded once, with their identity and the time.

### 5. Gate, fairness and artifacts

- **Thresholds (EV-F09, EV-O02):** `evaluation/thresholds.json` has a row per tier. A row sets:
  - minimum pass rates per dimension;
  - the dimensions a run must measure;
  - the largest allowed gap between cohorts (EV-F12).

  An agent uses the highest row at or below its tier. Higher tiers are stricter, and an item that could not run fails
  the gate.
- **Enforcement:** the default `enforce: all` blocks every failing agent. That is stricter than the requirement, which
  blocks external-facing agents only. `external` is available with an exception.
- **Red-team sets (EV-F13):** they are datasets of kind `red-team` and run through the same gate.
- **Artifacts (EV-F14, EV-S02):** a run is sealed as an artifact. It holds the scores (never answer text) and these
  links:
  - the agent;
  - the dataset version and its hash;
  - the prompt and model versions the turns reported;
  - the guardrail policy version;
  - the commit;
  - the judge.

  The SHA-256 of its canonical JSON detects any later change. The registry records the score with the artifact's
  location and hash (EV-I04), and storage is write-once in deployment.
- **Comparison (EV-F02, EV-F10):** runs on the same dataset version compare side by side (quality per dimension, p50
  and p95 latency, agent and judge tokens). Runs on different datasets are refused.

### 6. Automation

- **Regression (EV-F08):** `.github/workflows/evaluation-regression.yml` runs every agent's datasets in the
  `regression` environment, with no manual trigger, when any of these change:
  - models, routing, connectors, contracts or guardrail controls;
  - a prompt, signalled by the prompt store's `prompt-published` dispatch.
- **Azure DevOps (EV-I01, AR-I04):** `build/evaluation-task.yml` is the release-pipeline step.
- **CI:** validates every shipped dataset.
- **The reference agent:** its tests run its golden dataset through the harness and gate it. A clone inherits the gate.
- **Runbook (EV-O04):** `docs/evaluation/runbook.md` covers adding a dataset, a check, a rubric and a threshold, and
  gating a release.

### 7. Synthetic items and the evaluation budget (EV-F16, EV-O03)

Added 2026-11-08.

- **Generation (EV-F16):** `evaluate generate` rewrites the messages of a usable seed dataset through the LLM gateway,
  on the generator's own virtual key and a pinned model. Each item keeps its seed's persona, data classes and
  expectation, with invented details only.
  - **Seed:** a seed that fails validation is refused, so generation never starts from unreviewed or regulated text.
  - **Dropped replies:** a reply the detector packs flag, or one that is not the expected JSON, is dropped and
    counted, never written (EV-S01).
  - **Pending:** every item is `pending`, and its `source` names the seed item and the generator model.
- **Review (EV-F15, EV-F16):** `evaluate approve` records each decision on the item: approved or rejected, by whom, and
  when.
  - Only approved items run.
  - A synthetic item also needs a named reviewer, so an approval cannot be made silently by editing the file.
- **Budget (EV-O03):** `evaluate run --max-tokens` takes the agent's evaluation budget for a run, agent and judge tokens
  together. The Azure DevOps step passes it per agent.
  - Once the budget is spent, the remaining items do not run. Each counts as failed, so an over-budget run cannot pass
    the gate by skipping items.
  - The artifact and the comparison report the budget, the tokens used and the items skipped. Judge tokens stay
    separate, and the judge's own virtual key caps its spend at the LLM gateway.

## Consequences

- **New items:**
  - `Evaluation.Harness`, `Evaluation.Cli` and `Evaluation.Tests`;
  - the `evaluation/` directory (thresholds, rubrics, a red-team set, a calibration set, the agents list);
  - the regression workflow and the Azure DevOps step.
- **Changed:**
  - turn results carry the model and the token count, and the trajectory outside production;
  - the agent test kit's simple runner is replaced by the harness.
- **Not covered yet:**
  - **Online evaluation of production traces (EV-F07):** since built in the control plane
    ([ADR-0023](0023-observability-control-plane.md) decision 8), over traces whose content the contract allows.
  - **Synthetic item generation (EV-F16):** since built (decision 7).
  - **The fairness report per release for member-facing agents (EV-F12):** the cohort gap is gated, but cohort
    definitions are the agent teams'.
  - **Commitments and adoption:** SME time (EV-A02), and a signed-off dataset per agent before exposure (EV-A01).
  - **Environment checks:** encrypted US-region storage (EV-N03) and the 30-minute suite timing (EV-N01).

## Verification

| Req | Verification |
|---|---|
| EV-F01, EV-S01, EV-F15 | `DatasetTests.CompleteDatasets_AreUsable`, `RegulatedData_RefusesTheVersion`, `IncompleteItems_AreRefused`; `GateAndReportTests.PromotedItems_AreRedactedAndPending`; CI validates every shipped dataset |
| EV-F06 | `DatasetTests.ClinicalSets_NeedSmeValidation`, `Kappa_MatchesAKnownValue` |
| EV-F02, EV-F10 | `GateAndReportTests.Comparisons_NeedTheSameDataset` |
| EV-F03, EV-N02, EV-I03 | `ScoringTests.Judge_ScoresThroughTheGatewayAndRepeats`, `UnstableJudges_Fail`, `Calibration_ReportsAgreement` |
| EV-F04, EV-F05 | `ScoringTests.AnswerChecks_Score`, `Trajectories_Score`, `SafetyAndBudgets_Score` |
| EV-F09, EV-F12 | `GateAndReportTests.Gates_ApplyTheTierRow`, `Gates_RefuseIncompleteOrUnfairRuns`, `ExternalEnforcement_ReportsInternalFailures` |
| EV-F11 | `GateAndReportTests.ReviewQueue_RecordsReviewers` |
| EV-F13 | `ProductionPathTests.RedTeamSets_RunThroughTheSameGate` |
| EV-F14, EV-S02, EV-I04 | `GateAndReportTests.Artifacts_DetectTampering`, `Publishing_RecordsTheArtifactHash`; `ProductionPathTests.Runs_UseTheProductionPath` (links) |
| EV-I02 | `ProductionPathTests.Runs_UseTheProductionPath`, `InvalidDatasets_DoNotRun`; `GateAndReportTests.Trajectories_StayOutOfProduction` |
| EV-F16 | `SyntheticTests.Generation_WritesPendingItemsAndDropsFlaggedText`, `UnusableSeeds_AreRefused`, `Review_IsTrackedAndNamed` |
| EV-O03 | `ProductionPathTests.Budgets_StopTheRun` |
| EV-I01, EV-F08 | The `evaluate` CLI exit codes; `evaluation-regression.yml`; `build/evaluation-task.yml`; `ClaimsAssistantTests.GoldenDataset_PassesTheGate` |
