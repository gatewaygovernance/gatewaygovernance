#!/usr/bin/env bash
# Provisions one application agent identity (ADR-0024, ID-03); run by build/agent-identity-task.yml under the
# environment's provisioning service connection. Every input arrives as an environment variable, never inlined into the
# script, and is validated before any call to Azure.
#
# The step refuses to take over an identity that already exists for another agent: if the identity's registry id or
# sponsor tag differs from the request, or its federated credentials name another issuer or subject, nothing is
# deployed. Changing an existing identity's subject is a platform-team change, not an agent pipeline's.
#
#   AGENT_KEY REGISTRY_ID SPONSOR_ID ENVIRONMENT CLUSTER_ISSUER NAMESPACE LOCATION  (all required)
#
# The template is fixed here, not an input: a pipeline variable would otherwise reach the script as an environment
# variable and could swap it.
set -euo pipefail

fail() { echo "##vso[task.logissue type=error]$1"; echo "$1" >&2; exit 1; }

slug='^[a-z0-9-]{3,40}$'
guid='^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'

[[ "${AGENT_KEY:-}" =~ $slug ]] || fail "agentKey must match $slug."
[[ "${NAMESPACE:-}" =~ $slug ]] || fail "namespace must match $slug."
[[ "${REGISTRY_ID:-}" =~ $guid ]] || fail "registryId must be a GUID."
[[ "${SPONSOR_ID:-}" =~ $guid ]] || fail "sponsorId must be a GUID."
case "${ENVIRONMENT:-}" in dev|staging|prod) ;; *) fail "environment must be one of dev, staging, prod." ;; esac
[[ "${CLUSTER_ISSUER:-}" =~ ^https://[A-Za-z0-9.-]+(/[A-Za-z0-9._-]+)*/?$ ]] || fail "clusterIssuer must be an https URL."
[[ "${LOCATION:-}" =~ ^[a-z0-9]{3,30}$ ]] || fail "location must be an Azure region name."

group="rg-agent-identities-${ENVIRONMENT}"
name="id-agent-${AGENT_KEY}-${ENVIRONMENT}"
subject="system:serviceaccount:${NAMESPACE}:${AGENT_KEY}"
template="deploy/azure/identity/application-agent.bicep"

# A failed lookup fails the step; only an empty answer means the identity does not exist yet.
existing=$(az identity list --resource-group "$group" \
  --query "[?name=='${name}'].[tags.\"mcp-registry-id\", tags.\"mcp-sponsor\"]" -o tsv)
if [[ -n "$existing" ]]; then
  IFS=$'\t' read -r existingRegistry existingSponsor <<< "$existing"
  [[ "${existingRegistry,,}" == "${REGISTRY_ID,,}" ]] \
    || fail "$name belongs to another registry agent; refusing to take it over."
  [[ "${existingSponsor,,}" == "${SPONSOR_ID,,}" ]] \
    || fail "$name has another sponsor; a sponsor change goes through the registry and the platform team."
  while IFS=$'\t' read -r credentialIssuer credentialSubject; do
    [[ -z "$credentialIssuer$credentialSubject" ]] && continue
    [[ "$credentialIssuer" == "$CLUSTER_ISSUER" && "$credentialSubject" == "$subject" ]] \
      || fail "$name is federated with another issuer or subject; changing it needs the platform team."
  done < <(az identity federated-credential list --resource-group "$group" --identity-name "$name" \
    --query "[].[issuer, subject]" -o tsv)
fi

outputs=$(az deployment group create \
  --resource-group "$group" \
  --name "agent-identity-${AGENT_KEY}-${ENVIRONMENT}" \
  --template-file "$template" \
  --parameters agentKey="$AGENT_KEY" registryId="$REGISTRY_ID" sponsorId="$SPONSOR_ID" environment="$ENVIRONMENT" \
               clusterIssuer="$CLUSTER_ISSUER" namespace="$NAMESPACE" location="$LOCATION" \
  --query "[properties.outputs.principalId.value, properties.outputs.clientId.value]" -o tsv)
read -r -d '' principalId clientId <<< "$outputs" || true
[[ "$principalId" =~ $guid && "$clientId" =~ $guid ]] || fail "The deployment returned no identity."

echo "##vso[task.setvariable variable=agentPrincipalId;isOutput=true]$principalId"
echo "##vso[task.setvariable variable=agentClientId;isOutput=true]$clientId"
