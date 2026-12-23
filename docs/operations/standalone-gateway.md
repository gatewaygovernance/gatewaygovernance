# Running the MCP Gateway Without the AI Registry

ADR-0011 decision 4. The gateway can be adopted on its own. Policy then comes from a static file instead of the
registry's policy API.

## What you get, and what you do not

| Enforcement (both modes) | Governance (registry only) |
|---|---|
| Dual-token identity, scopes (token-scopes), token claim screening (token-claim-screening) | Agent registration, approvals and separation of duties |
| Deny-by-default grants per persona, rate limits | Lifecycle (draft, approved, active, suspended, retired) |
| Pinned tool, prompt and resource definitions (rug-pull defence) | Attestation, risk assessment, reconciliation |
| Inspection, audit, SIEM forwarding, admin plane | Contract history and the hash-chained registry audit trail |

The effective-controls report (`GET /admin/v1/controls` and the `controls.effective` audit event) shows
`integrations.policy: file`, so evidence states that the deployment was not governed by the registry.

## Configure

1. Write the policy file. Start from [`config/policy/effective-policy.example.yaml`](../../config/policy/effective-policy.example.yaml):
   - `servers` holds the catalog. Schemas may be written as YAML.
   - `agents` holds one entry per agent identity, with its grants.
   - A capability without `manifestHash` is pinned to the definition in the file.
2. Name the policy source explicitly. The gateway refuses to start without it, or when the settings contradict each
   other:

   ```yaml
   Integrations:
     Policy: file
     PolicyFile: /config/policy/effective-policy.yaml
   # and no Registry:BaseUrl
   ```

   With Helm, set `env.Integrations__Policy: file` and put the file's contents in `policyFile`. The chart mounts it
   and sets `Integrations__PolicyFile`.
3. Choose a messaging provider that does not need the registry. Use `Messaging:Provider: Redis` for several replicas
   (enforcement actions and cache invalidation are shared through Redis), or `InMemory` for a single replica.
4. Optionally, add a controls file (`config/controls/mcp-gateway.yaml`). Every control defaults to `enforce`.

## Change policy

Change the policy by editing the file, reviewing it, and rolling it out. The file is read once at startup, and an
invalid file stops the gateway, listing every problem:

- an unknown server or capability
- a principal listed twice
- a missing required field

Emergency blocking does not need a rollout: use the admin plane's enforcement endpoints (EP-01).

## Move to the registry later

Import the same servers and agents into the registry, then switch `Integrations:Policy` to `registry` and set
`Registry:BaseUrl`. The gateway enforces the same policy contract either way.
