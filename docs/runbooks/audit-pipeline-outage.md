# Audit Pipeline Outage

**Signal.** One of:

- `AuditBacklogHigh`: gateway audit buffer above 5,000 events.
- `AuditFailingClosed`: requests refused with `audit_unavailable`.
- `AuditExportLag`: registry trail entries not yet exported.

**Impact.** By design (ADR-0006), when the audit buffer reaches its threshold, the gateway refuses new requests. No agent traffic proceeds unaudited. This is a full outage for agents until the pipeline recovers.

## Diagnose

1. **Event Hubs:** namespace health, throttling (throughput units), and private endpoint and DNS resolution from the cluster.
2. **Gateway logs:** `Audit delivery failed (attempt N ...)` gives the exception type:
   - Authorization: check the managed identity role assignment (Data Sender).
   - Network: check the NetworkPolicy and private endpoint.
   - Throttling: Event Hubs throughput is insufficient.
3. **Registry export lag:** the same Event Hubs checks, plus registry logs for `Registry audit export failed`.
4. **Oversized events:** `platform_audit.events.oversized` and the critical log `exceeds the Event Hubs size limit` name the event id. A shortened event is delivered; a dropped one is a gap in the record, so open a security incident with its event id and trace.

## Act

- **Throttling:** raise throughput units or enable auto-inflate on the namespace. Buffered events drain automatically.
- **Authorization or network:** fix the role assignment, NetworkPolicy or DNS in IaC, then apply through the pipeline. A change made directly in the cluster is reverted by ArgoCD.
- **Regional outage:** fail over the Event Hubs geo-DR alias. Gateways reconnect through the alias.
- **Do not raise `Audit:FailClosedBacklog` to restore traffic.** That trades a control for availability, and needs the CISO's approval as an exception.

## Verify

- Backlog back to near zero.
- `audit_unavailable` decisions stop.
- In ADX, recent events arrive: `AuditEvents | where Timestamp > ago(10m) | count`.
- Nothing is lost: buffered events were retried until delivered.

## Escalate

Platform on-call, then the Azure messaging owners. Raise a P1 immediately when gateways fail closed.
