#!/usr/bin/env bash
# Deploys the agent identity boundary (ADR-0024, ID-03, HI-03) as a subscription deployment stack with deny settings:
# the stack's deny assignment stops every principal except the provisioning service connections from writing to the
# agent identity resource groups, so an identity cannot be hand-crafted there even by a subscription owner, and the
# policies stop an agent identity anywhere else. Each environment's connection holds Managed Identity Contributor on its
# own group only, so a dev pipeline cannot write a production identity.
#
#   deploy/azure/identity/deploy-boundary.sh <subscription> <location> <parameters file>
#
# The parameters file sets `environments` (name, approved OIDC issuers and provisioning service connection object id
# per environment). Run it from the platform's infrastructure pipeline with an approval; it is not part of an agent's
# pipeline.
set -euo pipefail

subscription="$1"
location="$2"
parameters="$3"
here="$(cd "$(dirname "$0")" && pwd)"
mapfile -t provisioners < <(jq -r '.parameters.environments.value[].provisionerPrincipalId' "$parameters")

az account set --subscription "$subscription"
az stack sub create \
  --name gg-agent-identity-boundary \
  --location "$location" \
  --template-file "$here/boundary.bicep" \
  --parameters "@$parameters" location="$location" \
  --deny-settings-mode denyWriteAndDelete \
  --deny-settings-apply-to-child-scopes \
  --deny-settings-excluded-principals "${provisioners[@]}" \
  --action-on-unmanage detachAll \
  --yes
