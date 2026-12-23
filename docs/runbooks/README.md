# Runbooks: MCP Gateway and Agent Registry

Plan item 6.8 (MG-O02). Each alert in [deploy/monitoring/alerts.yaml](../../deploy/monitoring/alerts.yaml) links to one of these. Every runbook follows the same shape: **Signal**, **Impact**, **Diagnose**, **Act**, **Verify**, **Escalate**.

| Runbook | Alerts / situations |
|---|---|
| [gateway-restart.md](gateway-restart.md) | Error rate high, replicas below minimum, rolling restart |
| [latency.md](latency.md) | p99 above 50 ms |
| [registry-failover.md](registry-failover.md) | Registry unreachable, change-propagation lag |
| [cache-flush.md](cache-flush.md) | Policy cache miss spike, stale policy after an urgent change |
| [audit-pipeline-outage.md](audit-pipeline-outage.md) | Audit backlog, gateways failing closed, export lag |
| [ep01-deny.md](ep01-deny.md) | Denying or suspending an agent, global deny-all |
| [break-glass.md](break-glass.md) | Emergency access and post-incident review |
| [agent-lifecycle.md](agent-lifecycle.md) | Retirement, pending credential revocations, departed sponsors, recertification, sweep stalled |
| [incident-compromised-identity.md](incident-compromised-identity.md) | DET-001/002/004/005, leaked agent credentials |
| [incident-regulated-data.md](incident-regulated-data.md) | DET-003/006, guardrail blocks or leaks of regulated data |
| [incident-upstream-outage.md](incident-upstream-outage.md) | Backend or model outage, upstream outcome class rising |
| [llm-gateway.md](llm-gateway.md) | LLM provider outage, budget exhaustion or store outage, DET-007 to DET-011 |
| [incident-wrong-answer.md](incident-wrong-answer.md) | A wrong or harmful answer reached an external user |
| [idp-outage.md](idp-outage.md) | Identity provider metadata unavailable or stale |
| [server-registration.md](server-registration.md) | Registering or changing an MCP server, manifest mismatch, circuit open, attestation expiry |
| [inspection-blocks.md](inspection-blocks.md) | Inspection block spike |
| [profile-change.md](profile-change.md) | Changing active compliance profiles, expiring vendor agreements |
| [gitops-drift.md](gitops-drift.md) | ArgoCD drift or sync failure |
| [observability.md](observability.md) | Control-plane drift and budget alerts, ingestion saturation, store outage, retention and access review |
| [../operations/disaster-recovery.md](../operations/disaster-recovery.md) | Restore, region rebuild, drills |

Common tools:

- **Gateway admin API** (operations network, MFA admin token): `https://mcp-gateway-admin.<env>:8081/admin/v1/...`
  Both gateways answer `/admin` only on the 8081 listener (matched by the socket's local port, never the Host
  header) and with 404 on the data-plane port; `ASPNETCORE_HTTP_PORTS` must list both `8080;8081`.
- **Registry API:** `https://registry.<env>/v1/...`
- **Dashboards:** Grafana "MCP Gateway & Registry".
- **Audit:** `GET /v1/audit/invocations` (registry; compliance reviewers and administrators).
