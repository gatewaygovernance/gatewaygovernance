#!/usr/bin/env bash
# Removes an environment that deploy.sh created (docs/deploy/azure.md#teardown):
#   1. stops if the audit archive's immutability policy is locked (that archive is retained by design), and otherwise
#      removes the unlocked policy so the archive can be deleted,
#   2. deletes the Entra app registrations entra.bicep created, and purges them from the directory's deleted items so
#      their names and api:// identifiers are free for the next deployment,
#   3. deletes the resource group,
#   4. purges the soft-deleted Azure OpenAI account, which otherwise keeps its name and model quota for 48 hours.
# The Key Vault cannot be purged (purge protection): its name stays reserved for 90 days, and deploy.sh recovers it
# when the same resource group is deployed again.
#
# Usage: teardown.sh <environment> [--yes]
# Requires: az (logged in), jq, and the out/<environment>/outputs.json deploy.sh wrote.
set -euo pipefail
source "$(dirname "$0")/lib.sh"

env="${1:?environment (dev|prod)}"
load_outputs "$env"
group="$(out resourceGroup)"
exists="$(az group exists --name "$group")"

echo "This permanently deletes resource group $group, everything in it (including audit data), and the environment's"
echo "Entra app registrations. It cannot be undone."
if [ "${2:-}" != "--yes" ]; then
  read -r -p "Type the resource group name to confirm: " answer
  [ "$answer" = "$group" ] || { echo "Not confirmed; nothing was deleted." >&2; exit 1; }
fi

if [ "$exists" = "true" ]; then
  echo "== Audit archive immutability"
  for account in $(az storage account list --resource-group "$group" --query "[?ends_with(name, 'auditarch')].name" -o tsv); do
    policy="$(az storage container immutability-policy show --resource-group "$group" --account-name "$account" \
      --container-name audit-archive -o json 2> /dev/null || echo '{}')"
    case "$(jq -r '.state // empty' <<< "$policy")" in
      Locked)
        echo "   $account: the immutability policy is locked, so the archive and its resource group cannot be deleted" >&2
        echo "   until the retention period ends. Nothing was deleted." >&2
        exit 1 ;;
      Unlocked)
        az storage container immutability-policy delete --resource-group "$group" --account-name "$account" \
          --container-name audit-archive --if-match "$(jq -r .etag <<< "$policy")" --output none
        echo "   $account: unlocked policy removed" ;;
      *) echo "   $account: no policy" ;;
    esac
  done
fi

echo "== Entra app registrations"
for appId in $(jq -r '[.appIds[], .controlPlaneUiClientId] | unique | .[]' "$outputs"); do
  objectId="$(az ad app show --id "$appId" --query id -o tsv 2> /dev/null || true)"
  if [ -z "$objectId" ]; then echo "   $appId: not found"; continue; fi
  spId="$(az ad sp show --id "$appId" --query id -o tsv 2> /dev/null || true)"
  az ad app delete --id "$appId"
  for id in "$objectId" ${spId:+"$spId"}; do
    az rest --method DELETE --url "https://graph.microsoft.com/v1.0/directory/deletedItems/$id" --output none 2> /dev/null || true
  done
  echo "   $appId: deleted and purged"
done

if [ "$exists" = "true" ]; then
  echo "== Resource group $group (10 to 30 minutes)"
  if ! az group delete --name "$group" --yes; then
    echo "   The resource group was not fully deleted; the remaining resources are listed by" >&2
    echo "   az resource list --resource-group $group. Fix the cause and run this script again." >&2
  fi
fi

echo "== Azure OpenAI purge"
for row in $(az cognitiveservices account list-deleted -o json \
    | jq -r --arg g "/resourcegroups/${group,,}/" '.[] | select(.id | ascii_downcase | contains($g)) | "\(.name)|\(.location)"'); do
  IFS='|' read -r name location <<< "$row"
  az cognitiveservices account purge --resource-group "$group" --name "$name" --location "$location"
  echo "   $name: purged"
done

echo "== Done. Key Vault $(out keyVaultName) stays soft-deleted for 90 days; deploy.sh recovers it into $group."
