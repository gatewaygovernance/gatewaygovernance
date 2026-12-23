#!/usr/bin/env bash
# Creates the platform's Key Vault secrets and certificates, and lets each workload read only its own
# (Key Vault Secrets User on the secret, never the vault). Idempotent: existing secrets are kept unless --rotate.
#
# Usage: bootstrap-secrets.sh <environment> [--rotate]
#   Reads out/<environment>/outputs.json (deploy.sh). Optional: MODEL_VENDOR_KEY for a vendor binding's key.
#
# Connection strings hold no password: PostgreSQL and Managed Redis authenticate the workload identity
# (Platform.Connections). They live in the vault only so every deployment, Entra or password based, mounts them the
# same way.
set -euo pipefail

env="${1:?environment}"
rotate="${2:-}"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
load_outputs "$env"

vault="$(out keyVaultName)"
vaultId="$(az keyvault show --name "$vault" --query id -o tsv)"
principal() { out "workloadIdentities.$1.principalId"; }
identityName() { out "workloadIdentities.$1.name"; }

exists() { az keyvault secret show --vault-name "$vault" --name "$1" --query id -o tsv >/dev/null 2>&1; }

# set_secret <name> <value>
set_secret() {
  if exists "$1" && [ "$rotate" != "--rotate" ]; then echo "   $1: kept"; return; fi
  az keyvault secret set --vault-name "$vault" --name "$1" --value "$2" --output none
  echo "   $1: set"
}

# set_certificate <name> <subject> <key type: RSA|EC>
set_certificate() {
  if exists "$1" && [ "$rotate" != "--rotate" ]; then echo "   $1: kept"; return; fi
  local policy
  policy="$(az keyvault certificate get-default-policy | jq --arg subject "$2" --arg kty "$3" '
    .x509CertificateProperties.subject = $subject
    | .x509CertificateProperties.validityInMonths = 12
    | .keyProperties.keyType = $kty
    | .keyProperties.keySize = (if $kty == "RSA" then 3072 else null end)
    | .keyProperties.curve = (if $kty == "EC" then "P-256" else null end)
    | .keyProperties.exportable = true
    | .secretProperties.contentType = "application/x-pkcs12"
    | .lifetimeActions = [{ action: { actionType: "AutoRenew" }, trigger: { daysBeforeExpiry: 30 } }]')"
  az keyvault certificate create --vault-name "$vault" --name "$1" --policy "$policy" --output none
  echo "   $1: issued (self-signed; replace with your CA's for production)"
}

# grant <secret name> <workload key>...
grant() {
  local secret="$1"; shift
  for workload in "$@"; do
    az role assignment create --assignee-object-id "$(principal "$workload")" --assignee-principal-type ServicePrincipal \
      --role "Key Vault Secrets User" --scope "$vaultId/secrets/$secret" --output none
  done
}

random() { openssl rand -base64 "$1" | tr -d '\n'; }

pg="$(out postgresHost)"
redis="$(out redisEndpoint),ssl=True,abortConnect=False"
connection() { echo "Host=$pg;Database=$1;Username=$(identityName "$2");SslMode=VerifyFull"; }

echo "== Key material ($vault)"
set_secret telemetry-subject-hmac "$(random 48)"
grant telemetry-subject-hmac mcpGateway llmGateway
set_secret mrtr-state-key "$(random 32)"
grant mrtr-state-key mcpGateway
set_certificate backend-client-cert "CN=mcp-gateway-backend-client" EC
grant backend-client-cert mcpGateway
# Data Protection encrypts the key ring with RSA, so this certificate is RSA.
set_certificate control-plane-ui-keyring-certificate "CN=control-plane-ui-keyring" RSA
grant control-plane-ui-keyring-certificate controlPlaneUi

echo "== Connection strings (no passwords)"
set_secret registry-db-connection "$(connection registry registry)"
grant registry-db-connection registry
set_secret observability-db-connection "$(connection observability observability)"
grant observability-db-connection observability
set_secret llm-budgets-connection "$(connection llm_budgets llmGateway)"
grant llm-budgets-connection llmGateway
set_secret redis-connection "$redis"
grant redis-connection mcpGateway llmGateway
set_secret observability-redis-connection "$redis"
grant observability-redis-connection observability
set_secret control-plane-ui-redis-connection "$redis"
grant control-plane-ui-redis-connection controlPlaneUi

if [ -n "${MODEL_VENDOR_KEY:-}" ]; then
  echo "== Model vendor key"
  set_secret model-vendor-key "$MODEL_VENDOR_KEY"
  grant model-vendor-key llmGateway
fi

echo "== Done. Next: scripts/bootstrap-databases.sh $env"
