# Gateway Restart and Error Rate

**Signal.** One of:

- `GatewayErrorRateHigh`: more than 1% of requests end with `decision=error`.
- `GatewayReplicasBelowMinimum`: fewer than 3 replicas.
- A planned rolling restart.

**Impact.** Errors are requests the gateway could not complete. Typical causes: a backend failure, a dependency unavailable, or an internal error. Below three replicas, a zone failure would cause an outage.

## Diagnose

1. Dashboard "Refusals by reason": find the top error reasons.
   - `backend_unavailable`: one server is failing. See [server-registration.md](server-registration.md). Its circuit opens automatically, and other servers are unaffected.
   - `policy_unavailable`: see [registry-failover.md](registry-failover.md).
   - `audit_unavailable`: see [audit-pipeline-outage.md](audit-pipeline-outage.md).
   - `internal_error`: check pod logs for `Unhandled gateway error`. The trace id in the log matches the audit record.
2. `kubectl -n mcp-gateway get pods -o wide`: look for crash loops, pending pods (capacity) and zone spread.
3. `kubectl -n mcp-gateway describe pod <pod>`: check readiness failures. `/readyz` lists the failing check: identity providers, state store, drain or audit.

## Act

- **Rolling restart:** `kubectl -n mcp-gateway rollout restart deploy/mcp-gateway`.
  - This is safe at any time. With maxUnavailable 0 and maxSurge 1, new pods are ready before old ones stop.
  - Leaving pods are drained: preStop runs, readiness drops, and in-flight requests finish within 30 s.
  - Sessions live in Redis, so agents keep their sessions.
- **Pending pods:** check cluster autoscaler events and node pool capacity in each zone. Topology spread requires zone balance.
- **Bad release:** `argocd app rollback mcp-gateway <previous-revision>`, then fix forward in git. Self-heal would otherwise reapply the bad revision.

## Verify

- Error ratio back below 1%.
- `kubectl get hpa mcp-gateway` shows at least 3 replicas.
- `/readyz` returns 200 on every pod.

## Escalate

Platform on-call, then the gateway engineering lead. Raise a P1 if errors exceed 5% for 10 minutes.
