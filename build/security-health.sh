#!/usr/bin/env bash
# Stack health scan (docs/operations/stack-health.md). Writes one file per scanned component to <out>/scans, named
# <kind>--<component>.json, for tools/StackHealth.Reporter:
#   dependencies--nuget.json          NuGet packages, direct and transitive (dotnet list package --vulnerable)
#   configuration--deploy.json        Dockerfiles, Helm charts and manifests under deploy/ (Trivy)
#   configuration--azure.json         the Bicep templates, compiled to ARM (Trivy; needs az)
#   image--<service>.json             each platform image, built from this checkout (Trivy)
#   image--<third party>.json         each third-party image in deploy/versions.env (Trivy)
#
#   build/security-health.sh [out-dir]      (default: artifacts/health; needs docker and the .NET SDK)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-artifacts/health}"
scans="$out/scans"
rm -rf "$scans" && mkdir -p "$scans" "$out/arm"
# shellcheck source=../deploy/versions.env
source deploy/versions.env

trivy() {
  docker run --rm -v "$PWD:/work" -v trivy-cache:/root/.cache -v /var/run/docker.sock:/var/run/docker.sock -w /work \
    "ghcr.io/aquasecurity/trivy:$TRIVY_VERSION" "$@" --quiet --ignorefile .trivyignore.yaml
}

echo "== Dependencies (NuGet)"
dotnet restore McpGateway.slnx > /dev/null
dotnet list McpGateway.slnx package --vulnerable --include-transitive --format json > "$scans/dependencies--nuget.json"

echo "== Configuration"
trivy config --format json --output "$scans/configuration--deploy.json" --helm-set name=stack-health-scan --skip-dirs deploy/azure deploy
if command -v az > /dev/null; then
  find deploy/azure -name '*.bicep' -not -path '*/modules/*' | while read -r template; do
    az bicep build --file "$template" --outfile "$out/arm/$(echo "${template#deploy/azure/}" | tr '/' '-' | sed 's/\.bicep$/.json/')"
  done
  trivy config --format json --output "$scans/configuration--azure.json" "$out/arm"
else
  echo "   az not found: Bicep templates not scanned"
fi

echo "== Platform images"
for image in mcp-gateway:gateway mcp-registry:registry llm-gateway:llm-gateway mcp-observability:observability \
  mcp-control-plane-ui:control-plane-ui mcp-guardrail:guardrail mcp-config-applier:config-applier mcp-stack-health:stack-health; do
  name="${image%%:*}"
  docker build -q -f "deploy/docker/${image##*:}.Dockerfile" -t "stack-health-scan/$name:local" . > /dev/null
  trivy image --format json --output "$scans/image--$name.json" "stack-health-scan/$name:local"
  echo "   $name"
done

echo "== Third-party images"
while IFS='=' read -r name reference; do
  [ -z "$name" ] && continue
  skip="$(echo "$THIRD_PARTY_SKIP_FILES" | sed -n "s/^$name=//p")"
  trivy image --format json --output "$scans/image--$name.json" ${skip:+--skip-files "$skip"} "$reference"
  echo "   $name${skip:+ (skipped $skip)}"
done <<< "$THIRD_PARTY_IMAGES"

echo "== Done: $scans"
