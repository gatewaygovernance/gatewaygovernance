# Registry Unreachable or Change Propagation Lagging

**Signal.** One of:

- `RegistryUnreachable`: gateways are serving stale policy or failing closed with `policy_unavailable`.
- `ChangePropagationLag`: more than 100 undispatched outbox events.

**Impact.**

- **Registry unreachable.** Gateways keep enforcing cached policies for up to `PolicyCache:HardTtl` (5 min) after their last refresh.
  - After that, calls for agents whose policy expired fail closed.
  - New agents cannot be resolved at all.
- **Propagation lag.** Contract changes, suspensions and catalog withdrawals do not reach gateways quickly. Each gateway still revalidates its policy cache with the registry every 30 s.

## Diagnose

1. Registry pods: `kubectl -n mcp-registry get pods`, `/readyz`.
2. Database: Flexible Server status, connections, failover events. HA failover typically takes 60–120 s.
3. Outbox lag:
   - Registry logs for `OutboxDispatcher`.
   - Service Bus namespace health.
   - The `registry_outbox_pending` trend.
   - On the subscribers (gateways), `platform_messaging_receive_errors_total` by `entity` and `source`, and the Error log
     `Service Bus processor error on <entity>`: a subscriber that cannot receive misses suspensions and cache flushes.

## Act

- **Database failover in progress:** wait up to 2 minutes, then confirm the registry reconnects.
- **Registry pods unhealthy:** `kubectl -n mcp-registry rollout restart deploy/registry`.
- **Database lost:** follow [disaster-recovery.md](../operations/disaster-recovery.md) (PITR).
- **Service Bus outage:** events stay in the outbox (transactional) and dispatch when it recovers.
  - For urgent suspensions in the meantime, use the gateway admin API directly ([deny-agent.md](deny-agent.md)). Gateway enforcement does not depend on the registry.

## Verify

- `registry_outbox_pending` drains to near zero.
- `RegistryUnreachable` clears.
- One agent's policy can be fetched: `GET /v1/gateway/policies/{principal}` as the gateway identity.

## Escalate

Platform on-call, then the database administrators. Raise a P1 if gateways fail closed.
