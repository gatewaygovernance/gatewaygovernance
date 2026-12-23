# ADR-0008: Migration Shadow Mode and Closing the Direct Path

**Status:** Accepted for build.
**Date:** 2026-10-03

## Context

- **Plan item 7.2:** pilot agents need a period in which the gateway logs decisions without enforcing them, so that
  contracts can be tuned and cut-over brings "zero unexpected denies".
- A blanket "log only" mode for the gateway would switch off controls the platform must never relax: identity,
  inspection, audit and emergency enforcement (EP-01). It would also be a single switch an attacker or a hurried operator
  could flip for every agent at once.
- **Plan item 7.4, MG-01:** once agents have migrated, direct agent-to-server paths must be closed so the gateway
  cannot be bypassed.
- **Plan item 7.5:** new agents must start on the gateway.

## Decision

1. **Shadow mode is narrow.** Only two denials are recorded instead of enforced:
   - a tool the contract does not grant (`not_granted`);
   - a rate ceiling (`rate_limited`), unless an operator has throttled the agent (EP-01), in which case its reduced
     ceilings are enforced.

   Everything else is always enforced: identity and session binding, agent lifecycle, EP-01 enforcement levels and
   global deny, attestation, manifest pinning, schema validation, inspection, and audit including fail-closed.
   - A shadowed tool must be an attested catalog tool on a server already in the agent's policy, outside any regulated
     category for a non-production identity (ID-01). The caller's persona must be listed in the policy and meet its
     assurance (AS-01). Results are inspected against the data classes the contract grants that persona, not the
     ones the tool declares.
   - Tools whose names collide across servers are not shadowed.
2. **Per agent, time-boxed and reviewed.**
   - The shadow period is a contract term (`shadowUntil`), at most 14 days after the contract takes effect.
   - It goes through the same submit, compliance review and independent approval workflow as grants.
   - It is covered by the database immutability guard, so it cannot be extended without a new reviewed version.
   - Enforcement resumes automatically when the period ends; nobody has to remember to switch it off.
3. **Two keys.** The contract term takes effect only where the platform sets `Gateway:AllowShadowMode=true`. The
   default is off, so production can opt out entirely and a contract alone cannot relax enforcement.
4. **Fully observable.**
   - Every would-be denial is audited with decision `allow` and reason `shadow:<reasons>`.
   - It counts as security-relevant, so it is forwarded to the SIEM.
   - The migration tracker (`MigrationStatus()`) counts these events per agent.
5. **Closing the direct path is declarative.**
   - Kubernetes servers: a gateway-only ingress NetworkPolicy chart (`deploy/helm/mcp-server-isolation`) is installed
     per server namespace by an ArgoCD ApplicationSet. Its trigger is `isolate: true` in the configuration repository,
     set once `ServerIsolationReadiness()` shows every dependent agent migrated.
   - The ArgoCD project for this rollout can only create NetworkPolicies, and only in MCP server namespaces.
   - Servers outside Kubernetes rely on mTLS-only listeners and private endpoints (see the playbook).
6. **A guardrail for new agents.** A CI check (`build/check_agent_endpoints.py`, reusable workflow) fails agent
   builds that point MCP clients anywhere but the gateway. The agent scaffold ships with it. Network policy remains the
   enforcement; the guardrail catches the mistake earlier.

## Consequences

- During a shadow period an agent can call ungranted (but attested and pinned) tools. The data exposure is bounded:
  - the data classes the contract already grants the persona;
  - inspection of results;
  - at most 14 days, on servers the agent's policy already includes.

  The risk is accepted for pilots and visible in the SIEM in real time.
- Rate ceilings do not protect backends from a shadowed agent. Per-server circuit breakers and EP-01 throttling remain
  available to operators.
- Operations must keep the configuration repository's migration file per server current. The isolation rollout is
  only as complete as that file. The supporting KQL functions are verified against the Kusto emulator in CI
  (`build/check_kql.py`).
