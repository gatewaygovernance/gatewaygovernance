#!/usr/bin/env bash
# Fetches the harness identity's credentials for the regression environment (ADR-0022): the pipeline's OIDC token is
# exchanged at the organisation's token service for one token per persona the harness may test as, the judge's virtual
# key, and the registry token. Adapt the exchange to your identity provider; nothing here is a stored secret.
#
#   build/evaluation-tokens.sh <token-endpoint> <output-dir>
#
# The token service answers {"personas": {"<persona>": "<token>"}, "judgeKey": "...", "registryToken": "..."}.
set -euo pipefail
endpoint="$1"
out="$2"
mkdir -p "$out"
oidc=$(curl -sS -H "Authorization: bearer $ACTIONS_ID_TOKEN_REQUEST_TOKEN" "$ACTIONS_ID_TOKEN_REQUEST_URL&audience=evaluation-harness" | jq -r .value)
bundle=$(curl -sS -X POST -H "Authorization: Bearer $oidc" "$endpoint")
for persona in $(jq -r '.personas | keys[]' <<< "$bundle"); do
  jq -r --arg p "$persona" '.personas[$p]' <<< "$bundle" > "$out/$persona.token"
done
jq -r .judgeKey <<< "$bundle" > "$out/judge.key"
jq -r .registryToken <<< "$bundle" > "$out/registry.token"
