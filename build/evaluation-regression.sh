#!/usr/bin/env bash
# Runs and gates every agent's datasets (evaluation/agents.json) against the regression environment (ADR-0022).
# Every run is sealed and recorded in the registry; any blocking gate fails the job after all agents ran.
#
#   build/evaluation-regression.sh <tokens-dir> <output-dir>
#
# The tokens directory holds one file per persona (<persona>.token) for the harness identity, plus judge.key (the
# judge's virtual key) and registry.token (the pipeline principal).
set -euo pipefail
cd "$(dirname "$0")/.."
tokens="$1"
out="$2"
mkdir -p "$out"
cli=(dotnet src/Evaluation/Evaluation.Cli/bin/Release/net10.0/evaluate.dll)
policy="controls@$(cat config/controls/*.yaml | sha256sum | cut -c1-16)"
token_args=()
for file in "$tokens"/*.token; do
  token_args+=(--token "$(basename "$file" .token)=$file")
done
failed=0

while read -r row; do
  agent=$(jq -r .agent <<< "$row")
  external=()
  if [ "$(jq -r .external <<< "$row")" = "true" ]; then external=(--external); fi
  while read -r dataset; do
    name="$agent-$(basename "$dataset" .json)"
    if ! "${cli[@]}" validate --dataset "$dataset" > "$out/$name.validation.json"; then
      echo "$dataset is not usable."
      failed=1
      continue
    fi
    "${cli[@]}" run --dataset "$dataset" --agent "$AGENT_BASE_URL/$agent/" "${token_args[@]}" \
      --thresholds evaluation/thresholds.json --tier "$(jq -r .tier <<< "$row")" "${external[@]}" \
      --guardrail-policy "$policy" --commit "${GITHUB_SHA:-local}" --out "$out/$name.json" \
      --rubrics evaluation/rubrics --judge-gateway "$JUDGE_GATEWAY" --judge-key-file "$tokens/judge.key" \
      --judge-model "$JUDGE_MODEL" --judge-version "$JUDGE_VERSION" \
      --registry "$REGISTRY_URL" --registry-token-file "$tokens/registry.token" --agent-id "$(jq -r .agentId <<< "$row")" \
      --artifact-location "$EVIDENCE_URL/$name-${GITHUB_SHA:-local}.json" || failed=1
  done < <(jq -r '.datasets[]' <<< "$row")
done < <(jq -c '.[]' evaluation/agents.json)

exit "$failed"
