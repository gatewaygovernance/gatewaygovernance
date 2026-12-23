#!/usr/bin/env bash
# Packs the MCP server SDK (ADR-0020) and the Agent SDK (ADR-0021) with the Platform libraries they depend on, for the organisation's package feed.
# Connector and agent repositories restore McpServer.*, Agent.*, Evaluation.* and Platform.* from that feed only.
#
#   build/pack-sdk.sh [output-dir]      (default: artifacts/packages; run after a Release build)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-artifacts/packages}"
for project in src/Platform/*/*.csproj src/McpServer/*/*.csproj src/Agent/*/*.csproj src/Evaluation/Evaluation.Harness/*.csproj; do
  dotnet pack "$project" -c Release --no-build -o "$out" -p:IsPackable=true >/dev/null
done
ls -1 "$out"
