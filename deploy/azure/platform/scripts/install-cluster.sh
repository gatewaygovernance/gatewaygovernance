#!/usr/bin/env bash
# Installs GatewayGovernance into the AKS cluster that deploy.sh created (docs/deploy/cluster-install.md):
#   cert-manager and the internal CA, Kyverno and the image admission policy, namespaces, database roles, every
#   platform service, the registry's GitOps content, the OpenTelemetry collector and the stack health scanner.
# Third-party images are mirrored into the platform registry first; platform images are the ones CI built and signed
# for --tag. Idempotent: re-run it to upgrade.
#
# Usage: install-cluster.sh <environment> [--tag <image tag>] [--admission enforce|audit] [--no-seed] [--components <list>]
#   --components comma-separated subset to install (default: all): registry, guardrail, observability (control plane,
#                UI and collector), mcp-gateway, llm-gateway, stack-health. Settings for the components left out
#                (e.g. a gateway's Integrations__Policy: file) come from the environment's values (docs/deploy/partial.md)
#   --tag        platform image tag in the registry (default: the current commit)
#   --admission  audit only logs unsigned platform images, for a first test before CI signs into this registry
#   --no-seed    skip applying config/ (agents, contracts, servers, models) to the registry
# Requires: az (logged in), kubectl, kubelogin, helm 3.16+, jq. Run scripts/bootstrap-secrets.sh first.
set -euo pipefail

env="${1:?environment}"; shift
tag="$(git rev-parse HEAD)"
admission=enforce
seed=true
components=registry,guardrail,observability,mcp-gateway,llm-gateway,stack-health
while [ $# -gt 0 ]; do
  case "$1" in
    --tag) tag="$2"; shift 2 ;;
    --admission) admission="$2"; shift 2 ;;
    --no-seed) seed=false; shift ;;
    --components) components="$2"; shift 2 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
done

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
load_outputs "$env"
for tool in az kubectl kubelogin helm jq; do command -v "$tool" > /dev/null || { echo "$tool is required" >&2; exit 1; }; done

acr="$(out acrLoginServer)"
acrName="${acr%%.*}"
tenant="$(out tenantId)"
proxy="$(out egressProxy)"
noProxy=".svc,.cluster.local,.azurecr.io,.vault.azure.net,.vaultcore.azure.net,.postgres.database.azure.com,.redis.azure.net,.servicebus.windows.net,.kusto.windows.net,.openai.azure.com,10.0.0.0/8"
values="$here/out/$env/values"
mkdir -p "$values"

step() { echo; echo "== $*"; }
# wants <component>: whether --components includes it.
wants() { [[ ",$components," == *",$1,"* ]]; }
client() { out "workloadIdentities.$1.clientId"; }
appId() { out "appIds.$1"; }
# repo_of / digest_of <image@sha256:...>
repo_of() { echo "${1%@*}"; }
digest_of() { echo "${1#*@}"; }
# platform_image <repository>: the CI-built image for --tag, pinned by digest.
platform_image() {
  local digest
  digest="$(az acr repository show --name "$acrName" --image "$1:$tag" --query digest -o tsv)" \
    || { echo "$acr/$1:$tag not found: let CI build and sign it, or pass --tag" >&2; exit 1; }
  echo "$acr/$1@$digest"
}
# render <template> <output>: fills ${...} placeholders from the deployment outputs.
render() {
  sed -e "s|\${TENANT_ID}|$tenant|g" -e "s|\${MCP_GATEWAY_APP_ID}|$(appId mcpGateway)|g" \
      -e "s|\${LLM_GATEWAY_APP_ID}|$(appId llmGateway)|g" -e "s|\${OPENAI_ENDPOINT}|$(out openAiEndpoint)|g" \
      -e "s|\${LOCATION}|$(out location)|g" "$1" > "$2"
}

step "Cluster credentials"
az aks get-credentials --resource-group "$(out resourceGroup)" --name "$(out aksName)" --overwrite-existing --only-show-errors
kubelogin convert-kubeconfig -l azurecli

step "Mirroring third-party images into $acr"
declare -A mirrored
for component in cert-manager-controller cert-manager-webhook cert-manager-cainjector cert-manager-startupapicheck \
  kyverno kyverno-init kyverno-background-controller kyverno-cleanup-controller kyverno-reports-controller otel-collector; do
  mirrored[$component]="$(mirror "$component")"
  echo "   ${mirrored[$component]}"
done

step "cert-manager $CERT_MANAGER_CHART and the internal CA"
cm_set=()
for part in "image:cert-manager-controller" "webhook.image:cert-manager-webhook" "cainjector.image:cert-manager-cainjector" "startupapicheck.image:cert-manager-startupapicheck"; do
  key="${part%%:*}"; ref="${mirrored[${part#*:}]}"
  cm_set+=(--set "$key.repository=$(repo_of "$ref")" --set "$key.digest=$(digest_of "$ref")")
done
helm upgrade --install cert-manager cert-manager --repo https://charts.jetstack.io --version "$CERT_MANAGER_CHART" \
  --namespace cert-manager --create-namespace --set crds.enabled=true "${cm_set[@]}" --wait --timeout 10m
kubectl apply -f "$repo/deploy/cluster/internal-ca.yaml"
kubectl -n cert-manager wait --for=condition=Ready certificate/platform-internal-ca --timeout=5m

step "Kyverno $KYVERNO_CHART and image admission ($admission)"
# apply_admission: applies the admission policies for this registry and waits until Kyverno enforces them.
apply_admission() {
  local action=Deny; [ "$admission" = audit ] && action=Audit
  sed -e "s|acr.example.azurecr.io|$acr|g" -e "s|validationActions: \[Deny\]|validationActions: [$action]|" \
    "$repo/deploy/admission/verify-platform-images.yaml" | kubectl apply -f -
  kubectl wait --for=jsonpath='{.status.conditionStatus.ready}'=true --timeout=2m \
    validatingpolicies.policies.kyverno.io/gatewaygovernance-platform-images-only \
    imagevalidatingpolicies.policies.kyverno.io/gatewaygovernance-verify-platform-images
}
# A cluster installed with Kyverno 1.19 has the policy as a ClusterPolicy, which 1.20 does not enforce and its chart
# refuses to upgrade over. 1.19 enforces the new policies too, so they take over before the old one goes.
oldPolicy=clusterpolicies.kyverno.io/gatewaygovernance-verify-platform-images
if kubectl get "$oldPolicy" > /dev/null 2>&1; then
  apply_admission
  kubectl delete "$oldPolicy"
fi
# Every Kyverno image comes from the mirror (global registry); the hooks that would pull other images are off. The
# chart still refuses to upgrade over legacy policies: helm checks for them itself when it renders the chart.
helm upgrade --install kyverno kyverno --repo https://kyverno.github.io/kyverno --version "$KYVERNO_CHART" \
  --namespace kyverno --create-namespace --set global.image.registry="$acr/mirror" \
  --set webhooksCleanup.enabled=false --set crds.migration.enabled=false \
  --set upgrade.legacyPolicyCheck.enabled=false --wait --timeout 10m
apply_admission

step "Namespaces"
for ns in mcp-gateway mcp-registry llm-gateway mcp-observability mcp-guardrail otel-collector stack-health platform-bootstrap operations ingress ingress-internal; do
  kubectl create namespace "$ns" --dry-run=client -o yaml | kubectl apply -f - > /dev/null
  kubectl label namespace "$ns" pod-security.kubernetes.io/enforce=restricted pod-security.kubernetes.io/warn=restricted --overwrite > /dev/null
done

step "Database roles"
"$here/scripts/bootstrap-databases.sh" "$env"

step "Platform images ($tag)"
declare -A image
for repository in mcp-registry mcp-gateway llm-gateway mcp-observability mcp-control-plane-ui mcp-guardrail mcp-config-applier mcp-stack-health; do
  image[$repository]="$(platform_image "$repository")"
  echo "   ${image[$repository]}"
done

step "Values ($values)"
render "$here/environments/templates/mcp-gateway-identity-providers.yaml" "$values/mcp-gateway-identity-providers.yaml"
render "$here/environments/templates/llm-gateway-identity-providers.yaml" "$values/llm-gateway-identity-providers.yaml"
render "$here/environments/templates/llm-gateway-providers.yaml" "$values/llm-gateway-providers.yaml"
authority="https://login.microsoftonline.com/$tenant/v2.0"
registryUrl="https://registry.mcp-registry.svc.cluster.local:8080"
guardrailUrl="https://guardrail.mcp-guardrail.svc.cluster.local:8080/v1/inspect"

# common <repository> <workload key>: image, identity, vault and the settings every service shares.
common() {
  cat <<EOF
image: { repository: "$(repo_of "${image[$1]}")", digest: "$(digest_of "${image[$1]}")" }
workloadIdentity: { clientId: "$(client "$2")", tenantId: "$tenant" }
keyVault: { name: "$(out keyVaultName)" }
env:
  OTEL_EXPORTER_OTLP_ENDPOINT: https://otel-collector.otel-collector.svc.cluster.local:4318
  OTEL_EXPORTER_OTLP_PROTOCOL: http/protobuf
  HTTPS_PROXY: "$proxy"
  NO_PROXY: "$noProxy"
  Messaging__ServiceBusNamespace: "$(out serviceBusNamespace)"
  Audit__EventHubsNamespace: "$(out auditEventHubsNamespace)"
  Audit__EventHubName: "$(out auditEventHubName)"
EOF
}

{ common mcp-registry registry; cat <<EOF
  Authentication__Authority: "$authority"
  Authentication__Audience: "$(appId registry)"
  Messaging__SubscriptionName: registry
  AuditPipeline__Export__EventHubsNamespace: "$(out auditEventHubsNamespace)"
  AuditPipeline__Adx__ClusterUri: "$(out adxClusterUri)"
  Registry__ApplyMigrationsOnStartup: "true"
  Reconciliation__CheckResources: "false"
EOF
} > "$values/registry.yaml"

{ common mcp-gateway mcpGateway; cat <<EOF
  Gateway__Environment: "$env"
  Gateway__PublicBaseUrl: https://mcp-gateway.mcp-gateway.svc.cluster.local:8080
  Registry__BaseUrl: "$registryUrl"
  Registry__Scope: api://mcp-registry/.default
  Messaging__SubscriptionName: mcp-gateway
  Admin__Authority: "$authority"
  Admin__Audience: "$(appId mcpGatewayAdmin)"
  Inspection__Guardrail__Endpoint: "$guardrailUrl"
  Inspection__Guardrail__Scope: api://mcp-guardrail/.default
EOF
} > "$values/gateway.yaml"

{ common llm-gateway llmGateway; cat <<EOF
  LlmGateway__Environment: "$env"
  Registry__BaseUrl: "$registryUrl"
  Registry__Scope: api://mcp-registry/.default
  Messaging__SubscriptionName: llm-gateway
  Admin__Authority: "$authority"
  Admin__Audience: "$(appId llmGatewayAdmin)"
  Integrations__Guardrail: service
  Inspection__Guardrail__Endpoint: "$guardrailUrl"
  Inspection__Guardrail__Scope: api://mcp-guardrail/.default
  ConfigDirectory: /config/llm-gateway
keyVault:
  name: "$(out keyVaultName)"
  objects:
    - { objectName: redis-connection, objectType: secret, fileName: State__RedisConnectionString }
    - { objectName: llm-budgets-connection, objectType: secret, fileName: ConnectionStrings__Budgets }
    - { objectName: telemetry-subject-hmac, objectType: secret, fileName: Telemetry__SubjectHmacKey }
EOF
} > "$values/llm-gateway.yaml"

{ common mcp-observability observability; cat <<EOF
  Authentication__Authority: "$authority"
  Authentication__Audience: "$(appId observability)"
  Messaging__SubscriptionName: observability
EOF
} > "$values/observability.yaml"

{ common mcp-control-plane-ui controlPlaneUi; cat <<EOF
  ControlPlaneUi__Authority: "$authority"
  ControlPlaneUi__ClientId: "$(out controlPlaneUiClientId)"
  ControlPlaneUi__ApiScope: api://mcp-observability/.default
EOF
} > "$values/control-plane-ui.yaml"

{ common mcp-guardrail guardrail; cat <<EOF
  Authentication__Authority: "$authority"
  Authentication__Audience: "$(appId guardrail)"
EOF
} > "$values/guardrail.yaml"

# install <release> <namespace> <values name> [extra helm args...]
install() {
  local release="$1" ns="$2" name="$3"; shift 3
  local controls=()
  local component
  component="$(sed -n 's/^  component: *\([a-z-]*\).*/\1/p' "$repo/deploy/helm/values/$name.yaml" | head -1)"
  [ -n "$component" ] && [ -f "$repo/config/controls/$component.yaml" ] && controls=(--set-file "controls.file=$repo/config/controls/$component.yaml")
  helm upgrade --install "$release" "$repo/deploy/helm/platform-service" --namespace "$ns" \
    -f "$repo/deploy/helm/values/$name.yaml" -f "$values/$name.yaml" "${controls[@]}" "$@" --wait --timeout 10m
  echo "   $release ready"
}

step "Platform services"
wants registry && install registry mcp-registry registry --set-file "configFiles.files.approved-stack\.yaml=$repo/config/approved-stack.yaml"
wants guardrail && install guardrail mcp-guardrail guardrail
wants observability && install observability mcp-observability observability
wants mcp-gateway && install mcp-gateway mcp-gateway gateway --set-file "configFiles.files.identity-providers\.yaml=$values/mcp-gateway-identity-providers.yaml"
wants llm-gateway && install llm-gateway llm-gateway llm-gateway \
  --set-file "configFiles.files.providers\.yaml=$values/llm-gateway-providers.yaml" \
  --set-file "configFiles.files.identity-providers\.yaml=$values/llm-gateway-identity-providers.yaml"
wants observability && install control-plane-ui mcp-observability control-plane-ui

if [ "$seed" = true ] && wants registry; then
  step "Registry content (config/, as the GitOps pipeline would apply it)"
  tar -C "$repo" -czf "$values/config.tgz" config
  kubectl -n platform-bootstrap create configmap registry-config --from-file=config.tgz="$values/config.tgz" --dry-run=client -o yaml | kubectl apply -f - > /dev/null
  kubectl -n platform-bootstrap delete job config-applier --ignore-not-found > /dev/null
  azureCli="$(mirror azure-cli)"
  kubectl apply -f - <<EOF
apiVersion: v1
kind: ServiceAccount
metadata:
  name: config-applier
  namespace: platform-bootstrap
  annotations: { azure.workload.identity/client-id: "$(client configApplier)", azure.workload.identity/tenant-id: "$tenant" }
automountServiceAccountToken: false
---
apiVersion: batch/v1
kind: Job
metadata: { name: config-applier, namespace: platform-bootstrap }
spec:
  backoffLimit: 1
  ttlSecondsAfterFinished: 3600
  template:
    metadata: { labels: { azure.workload.identity/use: "true" } }
    spec:
      serviceAccountName: config-applier
      restartPolicy: Never
      securityContext: { runAsNonRoot: true, runAsUser: 1654, seccompProfile: { type: RuntimeDefault } }
      volumes:
        - { name: work, emptyDir: { medium: Memory } }
        - { name: home, emptyDir: {} }
        - { name: archive, configMap: { name: registry-config } }
        - { name: ca, secret: { secretName: config-applier-ca, items: [ { key: ca.crt, path: ca.crt } ] } }
      initContainers:
        - name: prepare
          image: $azureCli
          env: [ { name: HOME, value: /home/az }, { name: HTTPS_PROXY, value: "$proxy" } ]
          command: [ sh, -c ]
          args:
            - >-
              python3 -m tarfile -e /archive/config.tgz /work &&
              az login --service-principal -u "\$AZURE_CLIENT_ID" -t "\$AZURE_TENANT_ID"
              --federated-token "\$(cat \$AZURE_FEDERATED_TOKEN_FILE)" --allow-no-subscriptions --output none &&
              az account get-access-token --scope api://mcp-registry/.default --query accessToken -o tsv > /work/token
          securityContext: { allowPrivilegeEscalation: false, capabilities: { drop: [ALL] } }
          volumeMounts: [ { name: work, mountPath: /work }, { name: home, mountPath: /home/az }, { name: archive, mountPath: /archive } ]
      containers:
        - name: apply
          image: ${image[mcp-config-applier]}
          args: [ --registry-url, "$registryUrl", --config-dir, /work/config ]
          env:
            - { name: REGISTRY_TOKEN_FILE, value: /work/token }
            - { name: SSL_CERT_DIR, value: "/etc/ssl/certs:/etc/platform-ca" }
          securityContext: { allowPrivilegeEscalation: false, readOnlyRootFilesystem: true, capabilities: { drop: [ALL] } }
          volumeMounts: [ { name: work, mountPath: /work, readOnly: true }, { name: ca, mountPath: /etc/platform-ca, readOnly: true } ]
---
apiVersion: cert-manager.io/v1
kind: Certificate
metadata: { name: config-applier-ca, namespace: platform-bootstrap }
spec:
  secretName: config-applier-ca
  commonName: config-applier.platform-bootstrap.svc
  dnsNames: [ config-applier.platform-bootstrap.svc ]
  privateKey: { algorithm: ECDSA, size: 256 }
  issuerRef: { kind: ClusterIssuer, name: platform-internal-ca }
EOF
  kubectl -n platform-bootstrap wait --for=condition=complete job/config-applier --timeout=10m
  kubectl -n platform-bootstrap logs job/config-applier -c apply | tail -20
fi

if wants observability; then
step "OpenTelemetry collector"
helm upgrade --install otel-collector "$repo/deploy/helm/otel-collector" --namespace otel-collector \
  --set image.repository="$(repo_of "${mirrored[otel-collector]}")" --set image.digest="$(digest_of "${mirrored[otel-collector]}")" \
  --set workloadIdentity.clientId="$(client otelCollector)" --set workloadIdentity.tenantId="$tenant" \
  --set proxy="$proxy" --set-file config="$repo/deploy/monitoring/otel-collector.yaml" --wait --timeout 10m
kubectl apply -f "$repo/deploy/monitoring/otel-collector-networkpolicy.yaml"
fi

if wants stack-health && wants observability; then
step "Stack health scanner"
{
  echo "images:"
  for repository in "${!image[@]}"; do echo "  - { name: $repository, reference: \"${image[$repository]}\" }"; done
  for component in "${!mirrored[@]}"; do echo "  - { name: $component, reference: \"${mirrored[$component]}\" }"; done
} > "$values/stack-health-images.yaml"
helm upgrade --install stack-health "$repo/deploy/helm/stack-health" --namespace stack-health \
  --set image.repository="$(repo_of "${image[mcp-stack-health]}")" --set image.digest="$(digest_of "${image[mcp-stack-health]}")" \
  --set workloadIdentity.clientId="$(client stackHealth)" --set workloadIdentity.tenantId="$tenant" \
  --set source="cluster-$env" --set proxy="$proxy" --set-file trivyIgnore="$repo/.trivyignore.yaml" \
  -f "$values/stack-health-images.yaml" --wait --timeout 5m
kubectl -n stack-health create job --from=cronjob/stack-health "stack-health-install-$(date +%s)" > /dev/null
fi

step "Done"
cat <<EOF
   Control-plane UI:  kubectl -n mcp-observability port-forward svc/control-plane-ui 8443:8080
                      then open https://localhost:8443 (the certificate is from the internal CA)
   MCP gateway:       kubectl -n mcp-gateway port-forward svc/mcp-gateway 9443:8080   (POST https://localhost:9443/mcp)
   Stack health:      the first scan is running; see the UI's Stack health page in a few minutes
   Next:              docs/deploy/live-test.md
EOF
