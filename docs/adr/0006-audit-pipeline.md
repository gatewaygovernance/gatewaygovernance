# ADR-0006: Audit Is a Control: Payload-Free Events, Fail-Closed Sink, Write-Once Archive

**Status:** Accepted for build. The immutability lock needs InfoSec sign-off before production. The SIEM format is
settled by [ADR-0028](0028-ocsf-siem-format.md) (native or OCSF 1.9.0).
**Date:** 2026-10-03

## Context

- **MG-07:** every tool invocation must be audited with agent, subject, tool, server version, data classes, decision and trace id. Records must be immutable, kept at least as long as the strictest active profile requires (HIPAA 6 years, SEC 17a-4 6 years WORM, SOX 7 years), and queryable by agent.
- **MG-I02:** security events must reach the SIEM.
- **Plan item 4.8:** treats a lost audit record as a control failure, not a telemetry gap.

## Decision

1. **One payload-free event per request** (`Platform.Audit.AuditEvent`, shared by gateways and the registry).
   - The event carries identifiers, decisions and inspection *counts by finding kind*.
   - It never carries tool arguments, results or tokens.
   - The fields a profile may require (`auditRequiredFields`) must exist in `AuditFields`; CI checks every shipped profile.
   - A field such as `sourceAddress` is populated only when an active profile requires it (data minimization).
2. **The audit stage is outermost.**
   - Every request yields exactly one event with its final decision (`allow`, `deny`, `throttle`, `error`), including refusals by identity, policy, enforcement, rate limiting and inspection.
3. **The fail-closed sink.**
   - Recording is a non-blocking enqueue into a bounded buffer, drained in batches to Event Hubs.
   - Undelivered batches are retried forever.
   - An event too large for Event Hubs (1 MB) can never be delivered, so it is not retried: its strings and lists are shortened, or if it still does not fit it is dropped, with a critical log and `platform_audit.events.oversized`. The gateway also records only registered methods (anything else is `unknown`) and cuts the reason to 256 characters, so an unauthenticated request cannot stall the sink (security audit 2026-11).
   - When the backlog reaches `FailClosedBacklog`, the gateway refuses new requests (`audit_unavailable`, 503). This continues until the pipeline catches up.
   - The threshold is below capacity, so requests already in flight can still record.
   - Outside Development and test hosts (`Testing`), a fail-closed sink refuses to start on a transport that loses events (`InMemory`, `Redis`); only Event Hubs and the HTTPS webhook qualify.
4. **The best-effort SIEM sink.**
   - Security-relevant events (any non-allow decision, inspection violation or break-glass use) go to a second sink. Its transport is Event Hubs or an HTTPS webhook.
   - It drops the oldest events rather than blocking traffic. The audit record is the system of record.
5. **Pipeline (IaC in `deploy/azure/audit`).**
   - **Ingestion:** Event Hubs, with Entra auth only, sends to ADX `AuditEvents` (90 days hot).
   - **Archive:** continuous export writes Parquet to a Blob container with a time-based immutability policy of the composed retention.
   - **Lock:** locking the policy is irreversible, so it is a separate approved step (`lock-immutability.sh`).
   - **No exfiltration path:** the ADX cluster restricts outbound access to the archive account and its own Event Hubs namespaces (`allowedFqdnList`), so a query cannot export audit data elsewhere.
   - **Sync check:** a unit test fails when the parameter file's retention falls below the composed retention of its profile set.
6. **The registry joins the same pipeline.**
   - Its hash-chained trail is exported in sequence order from a watermark, under an advisory lock.
   - Event ids derive from chain hashes, so a re-sent batch can be deduplicated.
7. **Queries are audited.**
   - `GET /v1/audit/invocations` (administrators and compliance reviewers) records an `AuditQueryRecord` in the chained trail before it runs.
   - In production it runs one parameterized KQL query over the hot table and the archive external table.
   - In development, a Redis-stream ingestor fills an append-only PostgreSQL table.

## Consequences

- An Event Hubs outage longer than the buffer stops agent traffic. This is the intended trade-off: no unaudited access. Capacity and threshold are sized for several minutes of peak load, and the outage alerts on the `audit.backlog` metric.
- Inspection and audit add about 0.2 ms at p99 ([MG-N01 evidence](../evidence/mcp-gateway-latency.md)).
- Changing active profiles to a longer retention requires redeploying the archive policy first. CI enforces this.
- The D1 guardrail adapter's wire contract is provisional until D1 publishes its API (see `GuardrailInspectionHook`).
