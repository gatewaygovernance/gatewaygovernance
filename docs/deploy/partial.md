# Partial deployments

Every component can run on its own ([ADR-0011](../adr/0011-control-configuration.md)). Each integration is an
explicit setting. A component refuses to start when a setting is missing, or when settings contradict each other,
so a partial deployment never silently loses a control. The effective-controls report (`GET /admin/v1/controls`,
and the `controls.effective` audit event) records which integrations a deployment runs with.

## What each component needs

| Component | Always needs | Optional integrations |
|---|---|---|
| **MCP gateway** | Redis (or in-memory for one replica), an identity provider, an audit sink | Registry (`Integrations:Policy: registry`, otherwise a static policy file), guardrail service, Service Bus (policy change events), the collector |
| **LLM gateway** | Redis, PostgreSQL (budgets), an identity provider, an audit sink, a model provider | Registry (policy, virtual keys), guardrail service, the collector |
| **Registry** | PostgreSQL, an identity provider | Service Bus (change events to the gateways), the audit store (Data Explorer, or PostgreSQL), Microsoft Graph and Resource Graph (reconciliation) |
| **Guardrail service** | An identity provider for its callers | Presidio (entity recognition), a content-safety classifier |
| **Control plane** | PostgreSQL, Redis, an identity provider, the collector | Registry (agent directory; without it, traces are unattributed), the LLM gateway (judge for online evaluation) |
| **Control-plane UI** | The control plane, Redis (key ring), a workforce identity provider | |
| **Audit store** | Event Hubs, Data Explorer, storage (`deploy/azure/audit`) | Key Vault diagnostics (secret access correlation) |

## Common shapes

### MCP gateway only

Enforcement without governance: identity, deny-by-default grants, pinned tools, inspection, rate limits and audit.
Policy comes from a version-controlled file. See [standalone gateway](../operations/standalone-gateway.md).

- **Infrastructure:** in the platform Bicep, keep network, AKS, ACR, Key Vault, Redis and the audit module; drop
  PostgreSQL, Service Bus and Azure OpenAI by removing their modules from `main.bicep`.
- **Install:** `install-cluster.sh <env> --components mcp-gateway --no-seed`, with `Integrations__Policy: file` and
  the policy file mounted (`policyFile` value) in the environment's gateway values.

### LLM gateway only

A governed model endpoint for existing agents: routing, budgets, inspection, audit.

- **Infrastructure:** network, AKS, ACR, Key Vault, Redis, PostgreSQL (budgets), Azure OpenAI, audit module.
- **Settings:** `Integrations__Policy: file` and `Integrations__Credentials: file` take the model allowlist and the
  virtual keys from files instead of the registry. `Integrations__Guardrail: library` runs inspection in process.

### Registry only

An inventory and approval system of record, before any gateway enforces it.

- **Infrastructure:** PostgreSQL and an identity provider. With `Registry__DispatchOutbox: false`, change events
  stay in the transactional outbox until messaging is added, and nothing is lost.
- **Use:** the API, plus the GitOps applier for configuration-owned entities.

### Gateways and registry, no control plane

Leave out the control plane, the UI and the collector, and leave `OTEL_EXPORTER_OTLP_ENDPOINT` unset: traces and
metrics then stay in process. Audit is unaffected, because it never depends on the collector.

## Locally, without Azure

`deploy/docker-compose.yml` runs PostgreSQL, Redis and Keycloak for development. The services' `Development`
settings use them, with Redis Streams for audit and messaging. See [local development](../getting-started/local-development.md).
