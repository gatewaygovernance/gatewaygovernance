#!/usr/bin/env bash
# Post-install smoke test (docs/deploy/live-test.md): every service answers /readyz over TLS verified against the
# internal CA, and the registry and control plane answer an authenticated call as the signed-in operator (who needs
# Registry.Reader or Registry.Admin, and Observability.Reader or Observability.Operator, e.g. through
# platformAdminGroupObjectId). Uses kubectl port-forward, so it needs no ingress.
#
# Usage: smoke-test.sh <environment>
set -euo pipefail

env="${1:?environment}"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
load_outputs "$env"

work="$(mktemp -d)"
trap 'kill $(jobs -p) 2> /dev/null || true; rm -rf "$work"' EXIT
kubectl -n cert-manager get secret platform-internal-ca -o jsonpath='{.data.ca\.crt}' | base64 -d > "$work/ca.crt"

failures=0
check() { if "$@" > /dev/null 2>&1; then echo "   ok    $label"; else echo "   FAIL  $label"; failures=$((failures + 1)); fi; }

# forward <namespace> <service> <local port>: port-forwards and waits until the port answers.
forward() {
  kubectl -n "$1" port-forward "svc/$2" "$3:8080" > /dev/null 2>&1 &
  for _ in $(seq 1 30); do (echo > "/dev/tcp/127.0.0.1/$3") 2> /dev/null && return 0; sleep 1; done
  return 1
}

# call <namespace> <service> <port> <path> [token]: HTTPS with the certificate checked for the service's DNS name.
call() {
  local host="$2.$1.svc"
  curl -fsS --max-time 20 --cacert "$work/ca.crt" --resolve "$host:$3:127.0.0.1" ${5:+-H "Authorization: Bearer $5"} "https://$host:$3$4"
}

echo "== Readiness"
port=18000
for service in mcp-registry/registry mcp-guardrail/guardrail mcp-observability/observability mcp-observability/control-plane-ui mcp-gateway/mcp-gateway llm-gateway/llm-gateway; do
  ns="${service%/*}"; name="${service#*/}"; port=$((port + 1))
  label="$name /readyz"
  if forward "$ns" "$name" "$port"; then
    check call "$ns" "$name" "$port" /readyz
  else
    echo "   FAIL  $label (port-forward)"; failures=$((failures + 1))
  fi
done

echo "== Authenticated calls (as $(az account show --query user.name -o tsv))"
registryToken="$(az account get-access-token --scope api://mcp-registry/.default --query accessToken -o tsv)"
observabilityToken="$(az account get-access-token --scope api://mcp-observability/.default --query accessToken -o tsv)"
label="registry GET /v1/agents"; check call mcp-registry registry 18001 /v1/agents "$registryToken"
label="control plane GET /v1/health"; check call mcp-observability observability 18003 /v1/health "$observabilityToken"
label="registry refuses no token"; check bash -c "! curl -fsS --max-time 20 --cacert '$work/ca.crt' --resolve registry.mcp-registry.svc:18001:127.0.0.1 https://registry.mcp-registry.svc:18001/v1/agents"

echo
if [ "$failures" -eq 0 ]; then echo "== All checks passed"; else echo "== $failures check(s) failed"; exit 1; fi
