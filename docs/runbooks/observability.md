# Control Plane: Ingestion, Drift and Budget Alerts, Access, Replay and Retention (CP-O03, ADR-0023)

**Owner.** The AI platform team owns the control plane and is on call for it through `mcp-platform-oncall`. Drift and
budget alerts go to each agent's escalation route for their severity, with its sponsor as a parallel target (CP-O04).
The sections below are the targets of the runbook link on every alert.

**Signal.** One of:

- An alert of kind `drift_*` or `budget_burn` on `sponsor-alerts`.
- `observability.ingest.saturated` rising, or the collector's sending queue growing.
- `/readyz` failing, or the store unreachable.
- An `observability.access` event that needs review (AU-03).

**Impact.** The control plane is off the request path. When it is down, agents and gateways keep serving, the
collector's file-backed queue holds spans, and audit events still reach the SIEM directly. Dashboards and alerts are
stale until it recovers.

## Diagnose

1. **Open the alert's trace** in the control-plane UI (`/traces/{traceId}`), or through the API:
   `GET /v1/traces/{traceId}` (Reader or Operator). To search the agent's last day: `/traces?agentId=<id>&from=<iso>`.
2. **Open the agent's dashboard** in the UI (`/agents/{id}`). `GET /v1/agents/{id}/dashboard` returns health, AI
   signals, cost, drift and the pack thresholds in one response.
3. **Ingestion:** compare `observability.ingest.spans` with the gateways' request counts. Exporters retry a `503`;
   a growing collector queue means the service is saturated or the store is slow.

### Drift evaluation score

The online evaluation pass rate fell by more than the pack's `evaluationDrop`.

- Search the low-scoring traces with `GET /v1/traces?agentId=<id>&from=<iso>` and open their scores.
- Check for a recent prompt publication, model change or connector change.
- Export the failing traces as dataset candidates (`POST /v1/exports`), and run the regression set against the
  previous prompt or model ([docs/evaluation/runbook.md](../evaluation/runbook.md)).

### Drift guardrail block rate

Guardrail blocks rose by more than `guardrailBlockRise`. Search for `inspection=block` in the window. If regulated data
is involved, follow [incident-regulated-data.md](incident-regulated-data.md). A rise in injection findings points to
an attack or a poisoned source: follow [inspection-blocks.md](inspection-blocks.md).

### Drift tool usage

The mix of tools the agent calls diverged from its baseline. Compare tool counts on the dashboard. A tool the agent
never used before can mean a prompt change, a new catalog entry, or manipulation: check the contract and catalog
changes, then the prompt store history.

### Drift output length

Mean output tokens moved by more than `outputLengthChange`. Look for a model or prompt change. Very long outputs also
raise cost, so check the budget panel.

### Drift refusal distribution

Finish reasons or turn outcomes (refusals, handoffs) changed. Search `reason=` and `outcomeClass=` in the window. A
burst of `authorization` refusals after a contract change is usually the contract. A model refusing more after a
provider change is a model change.

### Drift model change

A provider answered with a response model or model version not seen in the last seven days. This is **critical**.

- Treat it as an unannounced provider change (contract-authorization).
- Confirm on the LLM gateway that the binding and pinned version are unchanged ([llm-gateway.md](llm-gateway.md), DET-012).
- If the change is unexpected, pin or fail over the binding, and run the agent's golden and red-team sets before
  restoring traffic.

### Budget burn

The month-to-date spend passed 90% of the contract's monthly budget (**critical**), or the month-end forecast passes
it (**warn**).

- Use the cost panel (`GET /v1/agents/{id}/cost`) to break the spend down by persona, model and tool.
- The LLM gateway enforces the budget itself, so exhaustion refuses calls with `budget_exhausted`. Raising the budget
  is a contract change through review, never a toggle here.

## Act

- **Saturation:**
  - raise `Observability:MaxConcurrentWrites` or the replica count;
  - check database health;
  - the collector drains its queue once the service accepts again.
- **Store outage:** restore PostgreSQL ([../operations/disaster-recovery.md](../operations/disaster-recovery.md)).
  Spans buffered in the collector are replayed, and the receiver ignores duplicates.
- **Thresholds:** an Operator changes an agent's drift thresholds with `PUT /v1/agents/{id}/pack/drift`. Every change
  is audited (`pack.change`).
- **Content capture:**
  - it is never switched on here. It follows the access contract (OB-S01, ADR-0017 decision 8);
  - an agent that handles regulated data never keeps content;
  - viewing content needs `Observability.ContentReader`, and every view is audited (`content.view`).
- **Replay a suspect trace (OB-F15):** on the trace's page, choose a target and *Replay*. The comparison view opens
  with the original and replayed turns side by side.
  - It needs `Observability.Replayer` and `Observability.ContentReader`.
  - Targets are evaluation-environment deployments that operators configure under `Observability:Replay:Targets`,
    with the harness token per persona. Add the target namespace to the network policy egress.
  - A trace without captured content cannot replay (`409`).
  - Each caller may start `Observability:Replay:MaxPerHour` replays an hour (`429` beyond).
  - Every replay is audited (`trace.replay`).
- **UI sign-in fails:**
  - check the client secret mounted at `ControlPlaneUi:ClientSecretFile`, and the redirect URI
    `https://<ui host>/signin-oidc` registered at the identity provider;
  - check that the UI's app registration carries the control-plane app roles;
  - if sessions drop between replicas, check `ControlPlaneUi:DataProtectionRedis`, which holds the shared key ring.

## Verify

- `GET /readyz` is healthy.
- `observability.ingest.saturated` is flat, and the collector queue is empty.
- The alert does not fire again on the next monitor run (every 15 minutes by default).
- For a model change, the agent's evaluation runs pass.

## Retention and access review

- **Retention:**
  - audit-relevant spans are kept 2,192 days, other spans 30, content 7;
  - the purge runs daily;
  - `GET /v1/reports/storage` (Operator) gives bytes and estimated monthly cost per agent for the monthly cost
    review (CP-O02, OB-O04).
- **Access review (AU-03):** each quarter, review `observability.access` events in the SIEM, chiefly `content.view`,
  `trace.export` and `trace.replay`. Check them against the role assignments for `Observability.ContentReader`,
  `Observability.Exporter` and `Observability.Replayer`.

## Escalate

- To the platform team lead if ingestion stays saturated for more than an hour, or if the store cannot be restored
  within its recovery objective.
- To the security on-call for any `content.view` that does not match a ticket.
