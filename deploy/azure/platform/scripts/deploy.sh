#!/usr/bin/env bash
# Deploys the GatewayGovernance platform infrastructure to Azure (docs/deploy/azure.md):
#   1. registers the resource providers and features the templates need,
#   2. deploys main.bicep (network, AKS, ACR, data services, audit store, workload identities),
#   3. approves the audit store's managed private endpoint to its archive,
#   4. deploys entra.bicep (app registrations, app roles, service-to-service grants),
#   5. writes every output to out/<environment>/outputs.json for the cluster install (install-cluster.sh).
#
# Usage: deploy.sh <environment> <resource-group> <location> [control-plane-ui-redirect-uri]
#   environment: dev | prod (selects <environment>.bicepparam)
# Requires: az (logged in), jq. The account needs Owner (or Contributor + User Access Administrator) on the
# subscription, and Application Administrator in Entra for step 4.
set -euo pipefail

env="${1:?environment (dev|prod)}"
group="${2:?resource group}"
location="${3:?location}"
# The UI's sign-in redirect. The default suits a test reached with kubectl port-forward (install-cluster.sh prints it).
redirect="${4:-https://localhost:8443/signin-oidc}"

here="$(cd "$(dirname "$0")/.." && pwd)"
out="$here/out/$env"
mkdir -p "$out"

for tool in az jq; do command -v "$tool" >/dev/null || { echo "$tool is required" >&2; exit 1; }; done

echo "== Resource providers and features"
for ns in Microsoft.ContainerService Microsoft.ContainerRegistry Microsoft.KeyVault Microsoft.DBforPostgreSQL Microsoft.Cache \
  Microsoft.ServiceBus Microsoft.EventHub Microsoft.Kusto Microsoft.Storage Microsoft.CognitiveServices Microsoft.Network \
  Microsoft.ManagedIdentity Microsoft.OperationalInsights Microsoft.Monitor Microsoft.Insights Microsoft.Consumption; do
  az provider register --namespace "$ns" --output none
done
az feature register --namespace Microsoft.Compute --name EncryptionAtHost --output none
until [ "$(az feature show --namespace Microsoft.Compute --name EncryptionAtHost --query properties.state -o tsv)" = "Registered" ]; do
  echo "   waiting for EncryptionAtHost registration..."; sleep 20
done
az provider register --namespace Microsoft.Compute --output none

echo "== Resource group $group ($location)"
az group create --name "$group" --location "$location" --output none

# A Key Vault deleted with an earlier deployment of this resource group keeps its name for 90 days (purge protection),
# and the template gives the new vault that same name. Recover it so the deployment can update it.
for vault in $(az keyvault list-deleted --resource-type vault -o json \
    | jq -r --arg g "/resourcegroups/${group,,}/" '.[] | select(.properties.vaultId | ascii_downcase | contains($g)) | .name'); do
  echo "   recovering deleted Key Vault $vault"
  az keyvault recover --name "$vault" --output none
done
# A deleted Azure OpenAI account keeps its name (and model quota) for 48 hours, and the template would reuse that name.
for name in $(az cognitiveservices account list-deleted -o json \
    | jq -r --arg g "/resourcegroups/${group,,}/" '.[] | select(.id | ascii_downcase | contains($g)) | .name'); do
  echo "   Azure OpenAI account $name from an earlier deployment is still soft-deleted: run scripts/teardown.sh $env" >&2
  echo "   (it purges it), or deploy into a new resource group." >&2
  exit 1
done

# The operator's address and identity, unless the parameter file sets them: the address is allowed to the Key Vault
# (secret bootstrap) and, for a public API server, to Kubernetes.
overrides=()
if [ "$(az bicep build-params --file "$here/$env.bicepparam" --stdout | jq -r '.parametersJson | fromjson | .parameters.operatorIpRanges.value | length')" = "0" ]; then
  ip="$(curl -fsS https://api.ipify.org)"
  overrides+=(operatorIpRanges="[\"$ip/32\"]")
  echo "   operator address: $ip/32"
fi
operator="$(az ad signed-in-user show -o json)"
overrides+=(operatorPrincipalId="$(jq -r .id <<< "$operator")")

# Preflight: the Azure OpenAI deployments must be offered in their region with their SKU, or the deployment fails
# after AKS and the firewall are already built.
echo "== Preflight: Azure OpenAI models"
params="$(az bicep build-params --file "$here/$env.bicepparam" --stdout | jq '.parametersJson | fromjson | .parameters')"
defaults="$(az bicep build --file "$here/main.bicep" --stdout | jq '.parameters')"
aoaiLocation="$(jq -r --arg l "$location" '.openAiLocation.value // $l' <<< "$params")"
deployments="$(jq -c --argjson d "$defaults" '.openAiDeployments.value // $d.openAiDeployments.defaultValue' <<< "$params")"
offered="$(az cognitiveservices model list --location "$aoaiLocation" -o json)"
for row in $(jq -r '.[] | "\(.model)|\(.version)|\(.sku)"' <<< "$deployments"); do
  IFS='|' read -r model version sku <<< "$row"
  if jq -e --arg m "$model" --arg v "$version" --arg s "$sku" \
      'any(.[]; .kind == "OpenAI" and .model.name == $m and .model.version == $v and any(.model.skus[]?; .name == $s))' <<< "$offered" > /dev/null; then
    echo "   $model $version ($sku) is offered in $aoaiLocation"
  else
    echo "   $model $version ($sku) is not offered in $aoaiLocation: change openAiDeployments or openAiLocation" >&2
    exit 1
  fi
done

# Budget alerts go to the operator unless the parameter file names recipients. A guest account's sign-in name is not
# a mailbox, so its contact address is used instead.
budget="$(jq -r '.monthlyBudget.value // 0' <<< "$params")"
if [ "$budget" != "0" ] && [ "$(jq -r '.budgetContactEmails.value // [] | length' <<< "$params")" = "0" ]; then
  email="$(jq -r '[.mail, .otherMails[]?, .userPrincipalName] | map(select(. != null and (contains("#EXT#") | not))) | first // empty' <<< "$operator")"
  if [ -n "$email" ]; then
    overrides+=(budgetContactEmails="[\"$email\"]")
    echo "   budget alerts: $email"
  else
    echo "   no mailbox for the signed-in account: set budgetContactEmails in $env.bicepparam for budget alerts" >&2
  fi
fi

echo "== Platform (main.bicep) - 30 to 60 minutes"
az deployment group create --resource-group "$group" --name platform \
  --template-file "$here/main.bicep" --parameters "$here/$env.bicepparam" "${overrides[@]}" \
  --query properties.outputs --output json > "$out/platform.json"

value() { jq -r ".$1.value" "$out/platform.json"; }

echo "== Audit archive private endpoint approval"
archive="$(az storage account list --resource-group "$group" --query "[?ends_with(name, 'auditarch')].id | [0]" -o tsv)"
for connection in $(az network private-endpoint-connection list --id "$archive" --query "[?properties.privateLinkServiceConnectionState.status=='Pending'].id" -o tsv); do
  az network private-endpoint-connection approve --id "$connection" --description "ADX continuous export" --output none
done

echo "== Entra app registrations (entra.bicep)"
jq '{ workloadIdentities: { value: .workloadIdentities.value }, oidcIssuer: { value: .oidcIssuer.value } }' "$out/platform.json" > "$out/entra.parameters.json"
az deployment group create --resource-group "$group" --name entra \
  --template-file "$here/entra.bicep" --parameters "@$out/entra.parameters.json" controlPlaneUiRedirectUri="$redirect" \
  --query properties.outputs --output json > "$out/entra.json"

jq -s --arg group "$group" --arg location "$location" \
  '.[0] * .[1] | with_entries(.value = .value.value) | .resourceGroup = $group | .location = $location' \
  "$out/platform.json" "$out/entra.json" > "$out/outputs.json"
echo "== Done. Outputs: $out/outputs.json"
echo "   Cluster: $(value aksName)   Registry: $(value acrLoginServer)   Key Vault: $(value keyVaultName)"
echo "   Next: scripts/bootstrap-secrets.sh $env, then scripts/install-cluster.sh $env"
