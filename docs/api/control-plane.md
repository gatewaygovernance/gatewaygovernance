# Control plane API

The observability control plane ([ADR-0023](../adr/0023-observability-control-plane.md)) receives the platform's
traces, and serves the dashboards, search and evaluation workflows behind the control-plane UI. The reference is
[`openapi/control-plane.json`](openapi/control-plane.json).

- **Audience:** `api://mcp-observability`.
- **Audit:** every read of traces or content, every search (with its criteria) and every export is audited as an
  `observability.access` event. Readers see only the agents they sponsor; operators see every agent.

## Policies and roles

| Policy | Roles | Used for |
|---|---|---|
| `observability.ingest` | `Observability.Ingest` (the platform collector), `Observability.Ingest.Workload` | OTLP ingestion (`POST /v1/traces`, protobuf) |
| `observability.read` | `Observability.Reader`, `Observability.Operator` | Traces, sessions, agent dashboards, roll-ups, stack health |
| `observability.operate` | `Observability.Operator` | Pack thresholds, the storage report |
| `observability.feedback` | `Observability.Feedback`, Reader, Operator | Ratings, flags and comments on traces |
| `observability.export` | `Observability.Exporter` | Exporting traces as evaluation dataset items |
| `observability.replay` | `Observability.Replayer` and `Observability.ContentReader` and Reader or Operator | Replaying a trace against another prompt or model |
| `observability.report-health` | `Observability.HealthReporter` | Sending a stack health scan |

Captured content (prompts and completions kept under an access contract's capture rule) is returned only to callers
who also hold `Observability.ContentReader`. Each view is audited as `content.view`.

## Ingestion

The control plane accepts OTLP/HTTP protobuf from the platform collector only. The collector marks each span's source
trust: platform for the gateways, workload for agents and MCP servers. Workload spans never drive an agent's signals.
Writes are idempotent (an exporter retry is safe). Under load the control plane answers 503 with `Retry-After`, and
the collector's durable queue holds the spans (OB-N02).

## Stack health

`POST /v1/health/reports` and `GET /v1/health` are described in [stack health](../operations/stack-health.md).
