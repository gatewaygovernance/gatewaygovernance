#!/usr/bin/env bash
# Supply-chain gate (plan item 6.13, MG-O04, PCI DSS 6.3.2): fails on any vulnerable NuGet package (direct or
# transitive), produces CycloneDX SBOMs for the shipped services, and fails on disallowed or unknown licenses.
# Container image scanning and signing run in CI (.github/workflows/ci.yml).
#
#   build/supply-chain.sh [output-dir]      (default: artifacts/sbom)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-artifacts/sbom}"
mkdir -p "$out"

echo "== Vulnerability gate"
report=$(dotnet list McpGateway.slnx package --vulnerable --include-transitive 2>&1)
if echo "$report" | grep -q "has the following vulnerable packages"; then
  echo "$report"
  echo "Vulnerable packages found." >&2
  exit 1
fi
echo "No vulnerable packages."

echo "== SBOM"
dotnet tool restore >/dev/null
dotnet CycloneDX src/Gateway/Gateway.Host/Gateway.Host.csproj --output "$out" --filename mcp-gateway.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/Registry/Registry.Api/Registry.Api.csproj --output "$out" --filename registry.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/LlmGateway/LlmGateway.Host/LlmGateway.Host.csproj --output "$out" --filename llm-gateway.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/McpServer/McpServer.Sdk/McpServer.Sdk.csproj --output "$out" --filename mcp-server-sdk.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/Agent/Agent.Sdk/Agent.Sdk.csproj --output "$out" --filename agent-sdk.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/Observability/Observability.Api/Observability.Api.csproj --output "$out" --filename observability.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/Observability/Observability.Web/Observability.Web.csproj --output "$out" --filename control-plane-ui.cdx.json --output-format json >/dev/null
dotnet CycloneDX src/Guardrail/Guardrail.Api/Guardrail.Api.csproj --output "$out" --filename guardrail.cdx.json --output-format json >/dev/null
dotnet CycloneDX tools/StackHealth.Reporter/StackHealth.Reporter.csproj --output "$out" --filename stack-health.cdx.json --output-format json >/dev/null
ls -1 "$out"

echo "== License gate"
python3 build/check_licenses.py "$out/mcp-gateway.cdx.json" "$out/registry.cdx.json" "$out/llm-gateway.cdx.json" "$out/mcp-server-sdk.cdx.json" "$out/agent-sdk.cdx.json" "$out/observability.cdx.json" "$out/control-plane-ui.cdx.json" "$out/guardrail.cdx.json" "$out/stack-health.cdx.json" || python build/check_licenses.py "$out/mcp-gateway.cdx.json" "$out/registry.cdx.json" "$out/llm-gateway.cdx.json" "$out/mcp-server-sdk.cdx.json" "$out/agent-sdk.cdx.json" "$out/observability.cdx.json" "$out/control-plane-ui.cdx.json" "$out/guardrail.cdx.json" "$out/stack-health.cdx.json"
