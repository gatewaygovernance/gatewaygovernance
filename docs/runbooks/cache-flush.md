# Policy Cache Flush

**Signal.** One of:

- `PolicyCacheMissSpike`.
- An urgent contract or catalog change must take effect immediately, faster than the 30 s revalidation.

**Impact.** A flush makes every gateway refetch every policy from the registry, which spikes registry load briefly. Never flush repeatedly.

## Diagnose

- **Miss spike without a flush:** check Redis health. L2 is lost if Redis restarted.
- **Repeated `catalog-changed` events:** each one flushes all policies.
- **Registry overload:** see [registry-failover.md](registry-failover.md).

## Act

- **One agent:** registry change events (`contract-changed`, `agent-state-changed`) already invalidate that agent on every gateway. Confirm the event was published (outbox drained).
- **Everything:**
  1. Admin API, MFA admin token: `POST /admin/v1/policy-cache/flush`.
  2. This clears L2 in Redis, and every replica drops its L1 through Redis pub/sub.

## Verify

The cache hit ratio recovers within minutes, and the registry request rate returns to baseline.

## Escalate

Platform on-call.
