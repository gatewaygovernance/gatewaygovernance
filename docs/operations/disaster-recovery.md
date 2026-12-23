# Disaster Recovery: MCP Gateway and Agent Registry

Plan items 6.5 and 6.9; requirements MG-N02 (BIA category one), MG-N04 (configuration restorable from git within the RTO) and RG-O02 (tested backup and restore).

> **Targets are proposed.** Confirm them against the BCP's category-one values with the BCP owner before go-live.

## Recovery objectives

| Component | State | RPO | RTO | How |
|---|---|---|---|---|
| Gateway | Stateless pods. Configuration is in git. | 0 (config in git) | 30 min | ArgoCD resyncs the chart and values into a healthy cluster or region. |
| Shared state (Redis) | Sessions, policy cache, enforcement, rate counters, verdicts | n/a (reconstructible) | 15 min | See note below. |
| Registry database | System of record and chained audit trail | 5 min | 1 h | Flexible Server zone-redundant HA, PITR (35 days), geo-redundant backup |
| Audit pipeline | Event Hubs → ADX → immutable Blob | 0 for accepted requests | 1 h | See note below. |
| Configuration | Helm values, IdP YAML, profiles, agents/contracts/servers | 0 | 30 min | Everything lives in git, applied by ArgoCD and the registry config pipeline (MG-N04). |

**Redis recovery.** Rebuilt empty, with these effects:

- **Sessions:** agents re-initialize.
- **Caches:** refill from the registry.
- **Enforcement:** levels are re-applied from the registry's mirrored records. See the restore checklist.

**Audit pipeline recovery.**

- **Why RPO 0:** gateways fail closed when audit is backed up, so no request is served unaudited.
- **Event Hubs:** geo-DR pairing.
- **ADX:** follower database.
- **Archive:** a GZRS write-once archive.

**Enforcement after a Redis loss.** Enforcement state lives in Redis, and the registry keeps an audited mirror (`enforcement-changed`). After a Redis rebuild, re-apply in-force denials and suspensions from `GET /v1/enforcement-records` before reopening traffic. The reconciliation job then reports any remaining `enforcement-mismatch`.

## Archive retrieval (AU-I02)

Audit events stay 90 days in the hot table and for the composed retention (six years under HIPAA) in the write-once
archive, as daily Parquet partitions behind the `AuditArchive` external table.

1. **One agent or trace:** `GET /v1/audit/invocations?agentId=<id>&from=<UTC>&to=<UTC>` searches the hot and cold
   tiers in one query, and the query itself is recorded in the registry trail (call-audit).
2. **Ad hoc, as an auditor:** query the archive directly; the day partition keeps the scan small:
   ```kusto
   AuditArchive
   | where Timestamp between (datetime(2026-05-01) .. datetime(2026-05-02)) and AgentId == guid(<id>)
   | project Timestamp, EventType, Decision, Reason, TraceId, ChainSequence, ChainHash
   ```
3. **Bulk restore for an investigation:** copy the range into a working table, which is deleted when the case closes:
   ```kusto
   .set-or-append AuditRestore <| AuditArchive | where Timestamp between (datetime(2026-05-01) .. datetime(2026-06-01))
   ```
4. **Integrity:** registry entries carry `ChainSequence` and `ChainHash`. Compare a restored entry with
   `GET /v1/audit/verify` for the same sequence; gateway events are matched by `EventId` with the SIEM's copy.

## Audit delivery (AU-N01)

Delivery is durable end to end: each source buffers in its event sink and fails closed once the backlog passes
`Audit:FailClosedBacklog`, Event Hubs keeps three replicas, and ADX seals ingestion batches within 30 seconds.

- **Latency:** `AuditDeliveryLatency()` gives P50 and P99 of ingestion time minus event time per source. P99 must stay
  under 5 minutes.
- **Loss:** `AuditDeliveryCounts()` gives events per source and hour; compare them with each source's
  `platform_audit_events_delivered_total`. The shortfall must stay below 0.01 %.
- Both are run monthly and under the load test; the result is kept as evidence.

## Registry restore (PITR)

1. Freeze writes: scale the registry to 0 replicas. The config pipeline is paused automatically because the API is unavailable.
2. Restore to a new server at the chosen point in time:
   ```bash
   az postgres flexible-server restore --resource-group <rg> --name <new-server> --source-server <server> --restore-time "<UTC timestamp>"
   ```
   For a regional disaster, use `geo-restore` into the paired region.
3. Point the registry's `ConnectionStrings__Registry` secret (Key Vault) at the new server. ArgoCD restarts the pods. Do not run migrations; the schema is restored with the data.
4. **Verify integrity** before reopening:
   - `GET /v1/audit/verify` must report `intact: true`. Any break means the restore point is unusable, so pick an earlier one.
   - `UPDATE audit_events ...` must be rejected (append-only triggers restored).
   - Compare `eventsVerified` with the last value in the operations log.
5. Scale the registry back up. Gateways serve cached policy throughout, until `HardTtl`. Expect `RegistryUnreachable` alerts during the window.
6. Re-run reconciliation (`POST /v1/reconciliation/runs`) and resolve any drift.

The same checks run automatically in `RestoreDrillTests`: logical backup and restore into a fresh database, chain verification, immutability, and continued chaining.

## Gateway rebuild from git (MG-N04)

1. Provision the cluster from IaC.
2. Install ArgoCD and apply [deploy/argocd/applications.yaml](../../deploy/argocd/applications.yaml).
3. ArgoCD syncs the platform-service chart with `values/gateway.yaml` and the environment values from the configuration repository. The IdP YAML is mounted from git, and secrets come from Key Vault.
4. Readiness (`/readyz`) gates traffic. It covers identity providers, state store, drain and audit.

## Drills

| Drill | Frequency | Evidence |
|---|---|---|
| Registry PITR restore with chain verification | Quarterly | Restore log plus `/v1/audit/verify` output |
| Zone failure (cordon one zone's nodes under k6 load) | Semi-annual | k6 summary showing zero failed calls (PDB and zone spread) |
| Region rebuild from git | Annual | Timeline against RTO |
| Archive retrieval: one event at least six months old, by agent, matched to its SIEM copy (AU-I02) | Quarterly | Query output with `EventId`, `TraceId` and `ChainHash` |
| Audit delivery latency and loss (AU-N01) | Monthly and under load | `AuditDeliveryLatency()` and `AuditDeliveryCounts()` output against the delivered counters |
| Audit pipeline outage (Event Hubs unavailable) | Semi-annual | Gateways fail closed (`audit_unavailable`), recover, zero lost events (`AuditFailClosedTests` is the automated equivalent) |
