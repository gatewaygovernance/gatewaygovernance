# Latency Above Budget

**Signal.** `GatewayLatencyP99High`: gateway p99 above 50 ms for 10 minutes. The metric covers gateway processing, excluding backend time only where the backend is fast. Check whether a slow backend dominates.

**Impact.** Agents see slower tool calls. Sustained breaches violate the gateway latency budget.

## Diagnose

1. Dashboard latency panel: is p50 also elevated (system-wide), or only the tail?
2. Traces (Azure Monitor, `McpGateway` source): per-stage spans show where time goes (identity, session, policy, enforcement, rate limiting, inspection, backend).
3. Common causes:
   - **Policy lookups going to the registry.** Cache misses: check `PolicyCacheMissSpike`.
   - **Redis latency.** `/readyz` reports the Redis ping. Check the Azure Cache metrics.
   - **IdP metadata refreshes.** A token with an unknown key id forces an inline refresh, at most once per 30 s per issuer.
   - **Token-exchange cache misses.** IdP latency appears in the `exchange` span.
   - **Large results.** Inspection cost grows with result size; limited by `Inspection:MaxInspectedCharacters`.
   - **CPU saturation.** Compare HPA status and CPU throttling.

## Act

- **CPU:** confirm the HPA is scaling (maximum 9). Raise `autoscaling.maxReplicas` in the environment values in git if capacity is genuinely short.
- **Redis:** scale the cache tier, or fail over to the replica.
- **Cache misses:** see [cache-flush.md](cache-flush.md). Avoid repeated global flushes.
- **A single slow IdP or backend:** contact its owner. Only that traffic is affected.

## Verify

p99 is back under 50 ms. Re-run the k6 gate against staging (`tests/load/gateway-latency.js`) if a configuration change was made.

## Escalate

Platform on-call, then the gateway engineering lead.
