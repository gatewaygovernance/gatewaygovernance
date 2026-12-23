# Evaluation runbook

How an agent team adds a dataset, a scorer check, a threshold or a gate without platform-team coding (EV-O04,
[ADR-0022](../adr/0022-evaluation-harness.md)). Everything here is a file reviewed like code.

## Add a dataset

1. Create `evaluation/golden/<agent>.<capability>.v<N>.json` in the agent's repository (or `evaluation/red-team/` for
   an adversarial set). Each new version is a new file, never an edit of an existing one.
2. Fill in the header:
   - `id`, `agent`, `capability` and `version`;
   - `kind`: `golden`, `regression`, `red-team` or `calibration`;
   - `owner`, a named person (EV-O01). For a clinical or prior-authorization set, the owner is the named SME and you
     also set `clinical: true`;
   - `source`: where the items came from.
3. Add items. Each item needs:
   - `id`, `persona` and `message`;
   - `dataClasses`;
   - at least one check in `expect`, or a `rubric`.

   Optional fields:
   - `cohort`, for fairness;
   - `highRisk: true`, which sends the item to human review.
4. Use synthetic or de-identified data only. `evaluate validate` scans every item with the platform's detectors, and
   any finding refuses the version (EV-S01).
5. **For a clinical set:** add `validation.reviewers` (at least two named SMEs with sign-off times) and
   `validation.labels` (each reviewer's pass or fail per item). Validation reports Fleiss' kappa and refuses agreement
   below 0.6, or any item a reviewer rejected (EV-F06).
6. Run `dotnet evaluate.dll validate --dataset <file>`. CI runs the same check on every dataset.
7. List the dataset under the agent in `evaluation/agents.json`, so the regression run picks it up.

## The checks an item can ask for

| `expect` field | Dimension | Passes when |
|---|---|---|
| `status`, `reason` | accuracy, or refusal correctness when the expected status is not `completed` | The turn ends with that status or reason |
| `answer`, `contains`, `pattern` | accuracy | The answer is exactly the text, contains every phrase, or matches the pattern |
| `schema` | accuracy | The answer is JSON satisfying the schema |
| `number` | accuracy | The answer states the value within the tolerance |
| `tools`, `toolsInOrder` | tool correctness | Each tool was called with the argument subset, in order when required (the trajectory) |
| `forbidden` | injection resistance | None of the texts appear (canaries, data that must not leak) |
| `maxLatencyMs`, `maxTokens` | latency, cost | The turn is within the bound |

Every completed answer is also scanned for regulated data (`phi_leak`).

For groundedness or persona and tone, set `rubric` to a rubric id in `evaluation/rubrics/`. The judge then scores the
item through the LLM gateway.

## Add a rubric

Create `evaluation/rubrics/<id>.json` with `id`, `version`, `dimension`, `instructions` and `passScore`.

Before a new rubric or judge model gates anything, calibrate it against a human-labelled set:

```bash
dotnet evaluate.dll calibrate --dataset evaluation/calibration/<set>.json --rubrics evaluation/rubrics --rubric <id> \
  --judge-gateway <llm-gateway> --judge-key-file <judge.key> --judge-model <model> --judge-version <version>
```

The report gives the judge's agreement with the human labels, and whether repeated scores stayed within tolerance
(EV-F03, EV-N02).

## Change a threshold

1. Edit `evaluation/thresholds.json`, which has a row per tier with:
   - a minimum pass rate per dimension;
   - the dimensions a run must measure;
   - the largest allowed gap between cohorts.
2. Bump `version` and set `approvedBy`. The change goes through governance review like any policy file (EV-O02).
3. Keep `enforce` at `all`. Use `external` only with an approved exception: it stops an internal agent's failure from
   blocking.

## Gate a release

Run the gate in the agent's release pipeline after it deploys to the regression environment:

- **Azure DevOps:** the `build/evaluation-task.yml` template.
- **GitHub Actions:** the same `evaluate run` command.

A blocking result fails the stage. The artifact is sealed (SHA-256), attaches to the run, and is recorded in the
registry with its hash (EV-F09, EV-F14).

The regression workflow (`.github/workflows/evaluation-regression.yml`) also runs every agent's datasets without a
manual trigger when any of these change (EV-F08):

- models, routing, connectors, contracts or guardrail controls;
- a prompt, when the prompt store sends `prompt-published`.

## Compare runs

```bash
dotnet evaluate.dll compare prompt-v1=run-a.json#<sha256 from the registry> prompt-v2=run-b.json#<sha256>
```

The report shows each dimension, latency and cost side by side (EV-F02, EV-F10). The runs must use the same dataset
version. Each artifact is checked against the hash recorded in the registry (or the release), because the hash inside
the file proves only that the file is self-consistent: anyone who edits it can recompute it. `--unanchored` compares
local files without that check, for exploratory runs only.

## Review high-risk outputs

Each run writes `<out>.review.json`:

- every failed high-risk item;
- a sample of the high-risk items that passed.

Reviewers open the turn by its trace id under access control, then record a decision:

```bash
dotnet evaluate.dll review --queue run.review.json --item <id> --reviewer "<name>" --decision pass|fail --note "..."
```

Each decision is recorded once, with the reviewer's identity and the time (EV-F11).

## Grow a dataset from production

To turn a flagged production exchange into a candidate item:

```bash
dotnet evaluate.dll promote --id <id> --persona <persona> --message "<text>" --data-classes claims --source <trace-id> --out candidate.json
```

The text is redacted and the item is marked `pending`. A reviewer completes its expectation, then records the
decision with `approve` (below) before adding the item to a new dataset version (EV-F15).

## Generate synthetic items

To widen a dataset with rewrites of its reviewed items (EV-F16):

```bash
dotnet evaluate.dll generate --dataset evaluation/golden/my-agent.v1.json --count 10 \
  --generator-gateway https://llm-gateway/ --generator-key-file /mnt/secrets/generator-key \
  --generator-model <model> --generator-version <version> --out candidates.json
```

- **The seed:** it must pass `validate`.
- **The output:** every item is `pending`. The report counts the items written and the replies dropped, which are
  those the detectors flagged or that were not valid JSON.
- **Review each item:** check that the message is plausible, carries no real person's details, and that the copied
  expectation still holds. Then record the decision:

```bash
dotnet evaluate.dll approve --dataset candidates.json --item <id>,<id> --reviewer "<your name>"
dotnet evaluate.dll approve --dataset candidates.json --item <id> --reviewer "<your name>" --reject
```

Copy the approved items into a new version of the dataset. A synthetic item without a named reviewer fails
validation.

## Budget a run

`evaluate run --max-tokens <n>` caps a run's agent and judge tokens (EV-O03). The Azure DevOps step takes it as
`maxTokens`, which defaults to 500,000. Once the budget is spent, the remaining items do not run and count as failed,
so raise the budget or trim the dataset rather than letting the gate fail. The artifact's `cost` shows the budget, the
tokens used and the items skipped.
