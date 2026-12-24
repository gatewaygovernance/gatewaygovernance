#!/usr/bin/env bash
# The connector's release gates (ADR-0020), shared by every CI system so they cannot drift.
# Any failure blocks the release:
#   1. build with warnings as errors, and every test (conformance scan, manifest drift, contract verification)
#   2. the committed registration matches the code
#   3. the conformance scan of the published assembly
#   4. no vulnerable package, direct or transitive
#   5. a CycloneDX SBOM for the release
#   6. no secret in the repository
# Image scanning and signing run in the pipeline after these gates.
#
#   build/gates.sh [output-dir]      (default: artifacts)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-artifacts}"
mkdir -p "$out"

echo "== Build and test"
dotnet build ClaimsStatusConnector.slnx -c Release
dotnet test ClaimsStatusConnector.slnx -c Release --no-build --logger "trx;LogFilePrefix=results"

echo "== Manifest and conformance"
(cd src/ClaimsStatusConnector/bin/Release/net10.0 && dotnet ClaimsStatusConnector.dll --check-manifest "$OLDPWD/manifest/server.yaml" && dotnet ClaimsStatusConnector.dll --check-conformance)

echo "== Vulnerable packages"
report=$(dotnet list ClaimsStatusConnector.slnx package --vulnerable --include-transitive 2>&1)
if echo "$report" | grep -q "has the following vulnerable packages"; then
  echo "$report"
  echo "Vulnerable packages found." >&2
  exit 1
fi

echo "== SBOM"
dotnet tool restore >/dev/null
dotnet CycloneDX src/ClaimsStatusConnector/ClaimsStatusConnector.csproj --output "$out" --filename connector.cdx.json --output-format json >/dev/null

echo "== Secret scan"
docker run --rm -v "$PWD:/repo" ghcr.io/gitleaks/gitleaks:v8.21.2 detect --source /repo --no-banner --redact

echo "All gates passed."
