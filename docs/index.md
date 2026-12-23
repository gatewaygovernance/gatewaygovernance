# GatewayGovernance

**Governed, auditable AI agents: every model and tool call through gateways that enforce one policy, recorded in a
registry, observable end to end.**

GatewayGovernance is a source-available, modular security stack for AI agents. You can deploy the whole stack, or adopt
one component (the MCP gateway, the LLM gateway or the registry) and add the others later. Compliance regimes are
configuration profiles, so the same code serves healthcare, payments, banking or any other regulated domain.

<div class="grid cards" markdown>

- **Understand it**: [Architecture](getting-started/architecture.md) and the
  [decisions](adr/0001-dotnet-10-lts.md) behind it.
- **Run it locally**: [local development](getting-started/local-development.md), in minutes, with Docker.
- **Deploy it**: [Azure infrastructure](deploy/azure.md), the [cluster install](deploy/cluster-install.md), or a
  [partial deployment](deploy/partial.md). [AWS](deploy/aws.md) status.
- **Integrate with it**: the [API reference](api/README.md), with OpenAPI for every service, and the agent and MCP
  server SDKs.
- **Operate it**: [runbooks](runbooks/README.md), [stack health](operations/stack-health.md), and
  [disaster recovery](operations/disaster-recovery.md).
- **Trust it**: the [security audit](security/audit-2026-11.md), [supply chain](operations/supply-chain.md), and the
  [credential inventory](operations/credential-inventory.md).

</div>

## Components

| Component | What it does |
|---|---|
| MCP gateway | The one path from agents to MCP servers: identity, per-persona grants, inspection, pinned tools, audit |
| LLM gateway | The one path from agents to models: OpenAI-compatible, routing, inspection, budgets, audit |
| Registry | System of record for agents, tools, models, contracts, assessments and identities; serves policy |
| Guardrail | Regulated data, secrets, prompt injection and content safety detection |
| Control plane | Traces, AI signals, cost, drift, feedback, evaluation, replay and stack health, with a UI |
| SDKs and templates | The approved way to build agents and MCP servers, governed by default |

GatewayGovernance is licensed under the [GatewayGovernance Source-Available License 1.0](https://github.com/gatewaygovernance/gatewaygovernance/blob/main/LICENSE).
