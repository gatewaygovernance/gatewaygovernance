# MCP Server Registration, Manifest Mismatch, Circuit Open, Attestation Expiry

## Registering or changing a server (under 1 hour)

1. Open a PR in the configuration repository: `config/servers/<key>.yaml`. It holds:
   - the endpoint (HTTPS)
   - the token audience
   - the forwarding strategy (`token-exchange` by default)
   - the tools, with schemas, data classes, minimum scope and optional `inspectionMode`
2. CI validates the schema. The tool descriptions are screened for prompt injection, and the registry rejects suspicious ones.
3. After approval and merge, the pipeline applies the change through the registry API (pipeline identity only, pipeline-only-config). The registry pins each tool's manifest hash.
4. An approver activates the server: `POST /v1/catalog/servers/{key}/activate`.
5. Gateways pick it up on `catalog-changed`.
6. Onboarding time is measured from PR merge to registry-active.

A server that handles regulated data and uses `passthrough-mtls` needs an unexpired forwarding exception (`POST /v1/catalog/servers/{key}/forwarding-exception`, approver).

## `ToolManifestMismatch` (possible rug pull, C7)

**Meaning.** A server advertised a tool whose name, description or schema differs from what was reviewed and pinned.

**What has already happened.** The gateway refused the call and withheld the tool. The registry has withdrawn the tool's attestation, so no gateway exposes it.

**Act.**

1. Treat the change as untrusted until reviewed.
2. Contact the server owner: was the change intentional?
   - **Intentional:** re-register through the pipeline. The new description is screened and the hash re-pinned. Then re-attest the tool.
   - **Unintentional or unknown:** treat it as a compromise of the server. Retire it (`POST /v1/catalog/servers/{key}/retire`) and open a security incident.

## `BackendCircuitOpened`

A server failed `CircuitFailureThreshold` times in a row. Its tools fail fast with `backend_unavailable` for `CircuitOpenDuration`, then a probe is let through. Contact the server owner. Other servers are unaffected.

## `AttestationsExpiring`

Agents with expiring attestations will fail the registry's activation guard on their next transition. Owners re-attest: `POST /v1/agents/{id}/attestations`. The weekly report `GET /v1/reports/completeness` lists the gaps.
