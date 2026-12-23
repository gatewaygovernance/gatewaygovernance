#!/usr/bin/env bash
# The agent's release gates (ADR-0021), shared by every CI system so they cannot drift (AR-I04, AR-04). Any failure
# blocks the release:
#   1. build with warnings as errors, and every test, including the evaluation suite through the production path
#      (AR-I03) and the handoff, state and gateway tests
#   2. the conformance scan of the built assembly: no model provider SDK, second framework, vector store, database or
#      credential library (AR-F03, AR-G01, AR-F09, AR-01)
#   3. no vulnerable package, direct or transitive (AR-04)
#   4. a CycloneDX SBOM for the release (AR-04)
#   5. no secret in the repository (AR-01)
# The endpoint guardrail (MG-01) runs as its own workflow; image scanning and signing run after these gates.
#
#   build/gates.sh [output-dir]      (default: artifacts)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-artifacts}"
mkdir -p "$out"

echo "== Build and test (evaluation suite included)"
dotnet build ClaimsAssistant.slnx -c Release
dotnet test ClaimsAssistant.slnx -c Release --no-build --logger "trx;LogFilePrefix=results"

echo "== Conformance"
(cd src/ClaimsAssistant/bin/Release/net10.0 && dotnet ClaimsAssistant.dll --check-conformance)

echo "== Vulnerable packages"
report=$(dotnet list ClaimsAssistant.slnx package --vulnerable --include-transitive 2>&1)
if echo "$report" | grep -q "has the following vulnerable packages"; then
  echo "$report"
  echo "Vulnerable packages found." >&2
  exit 1
fi

echo "== SBOM"
dotnet tool restore >/dev/null
dotnet CycloneDX src/ClaimsAssistant/ClaimsAssistant.csproj --output "$out" --filename agent.cdx.json --output-format json >/dev/null

echo "== Secret scan"
docker run --rm -v "$PWD:/repo" ghcr.io/gitleaks/gitleaks:v8.21.2 detect --source /repo --no-banner --redact

echo "All gates passed."
