# Architecture

GatewayGovernance puts every AI agent's model and tool traffic through gateways that enforce one set of policies, and
keeps the record of what each agent is allowed to do in a registry. Compliance regimes (HIPAA, PCI DSS, GLBA, GDPR,
SOX, NIST 800-53) are **profiles**: configuration that turns controls on, not code
([ADR-0005](../adr/0005-compliance-profiles.md)).

```mermaid
flowchart LR
    person([Person]) --> agent
    subgraph Agents["Agents (Agent SDK)"]
        agent[Agent]
    end
    agent -- "workload token + person's token" --> mcpgw[MCP gateway]
    agent -- "workload token + person's token" --> llmgw[LLM gateway]
    mcpgw -- "mTLS / exchanged token" --> servers[MCP servers<br/>(MCP server SDK)]
    llmgw --> models[Model providers<br/>Azure OpenAI, vendors]
    mcpgw <-- "effective policy, catalog" --> registry[(Registry)]
    llmgw <-- "policy, virtual keys" --> registry
    mcpgw -. inspect .-> guardrail[Guardrail]
    llmgw -. inspect .-> guardrail
    registry -- "change events" --> bus{{Service Bus}}
    bus --> mcpgw
    mcpgw -- "content-free audit" --> audit[(Audit store<br/>Event Hubs → ADX → WORM)]
    llmgw --> audit
    registry --> audit
    mcpgw -- OTLP --> collector[Collector] --> cp[Control plane + UI]
    llmgw --> collector
    servers --> collector
    agent --> collector
    cp -- "agents, sponsors" --> registry
```

## Components

| Component | Role | Code | Decision |
|---|---|---|---|
| **MCP gateway** | The only path from agents to tools. Validates both tokens, enforces the access contract per persona, rate limits, inspects arguments and results, pins tool manifests, routes over mTLS, audits every call | `src/Gateway` | [ADR-0002](../adr/0002-token-forwarding-and-mtls.md), [0007](../adr/0007-tool-composition.md), [0009](../adr/0009-mcp-2026-07-28.md) |
| **LLM gateway** | The only path from agents to models. OpenAI-compatible API, allowlisted routing with failover, prompt and streaming completion inspection, content safety, budgets, audit | `src/LlmGateway` | [ADR-0017](../adr/0017-llm-gateway.md), [0019](../adr/0019-content-safety.md) |
| **Registry** | System of record: agents, sponsors, MCP servers, tools, models, access contracts, risk assessments, identities, compliance profiles; serves effective policy | `src/Registry` | [ADR-0004](../adr/0004-registry-system-of-record.md), [0012](../adr/0012-identity-personas-and-risk-tiers.md) |
| **Guardrail** | Detector packs (regulated data, secrets, prompt injection) and content safety, as a library in each gateway or a shared service | `src/Guardrail`, `src/Platform/Platform.Guardrail` | [ADR-0015](../adr/0015-guardrail-component.md) |
| **Audit pipeline** | Fail-closed, content-free audit from every component to Event Hubs, Data Explorer (90 days hot) and immutable archive storage | `src/Platform/Platform.Audit`, `deploy/azure/audit` | [ADR-0006](../adr/0006-audit-pipeline.md), [0018](../adr/0018-logging-and-audit-completeness.md) |
| **Control plane** | Traces, sessions, AI signals, cost, drift, feedback, evaluation datasets, replay, stack health; a UI behind workforce SSO | `src/Observability` | [ADR-0023](../adr/0023-observability-control-plane.md) |
| **Evaluation harness** | Datasets, scorers, a pinned judge, per-tier gates, recorded results | `src/Evaluation` | [ADR-0022](../adr/0022-evaluation-harness.md) |
| **Agent SDK, MCP server SDK** | The approved stacks for building agents and MCP servers, with identity, audit and the gateways built in | `src/Agent`, `src/McpServer`, `templates/` | [ADR-0021](../adr/0021-agent-sdk.md), [0020](../adr/0020-mcp-server-sdk.md) |

## Where the controls come from

The controls are designed from public guidance: the NIST AI Risk Management Framework, NIST SP 800-53 and SP 800-207
(zero trust), and the OWASP Top 10 for LLM applications. Each switchable
control has a readable key (`write-approval`) and references to the SP 800-53 controls it relates to. The
[control mapping](../security/control-mapping.md) lists them all, with how close each match is and the OWASP and MITRE
ATLAS threats it addresses.

## Security model in brief

- **No secrets for workloads.** Every service, agent and pipeline authenticates with a workload identity: Entra
  workload identity federation in AKS, GitHub OIDC in CI. Data services accept only those identities
  ([Azure deployment](../deploy/azure.md)).
- **Two identities per call.** The agent (actor) and the person it acts for (subject) are both validated, both
  checked against the contract, and both audited. A person's persona decides what the agent may do for them.
- **Deny by default, fail closed.** Unknown agents, tools, models or personas are refused. A policy, audit or
  inspection dependency that is unavailable stops the call; it never waves it through.
- **Content stays out of logs and audit.** Audit records who, what, when and the decision, never the payload.
  Captured content for evaluation is opt-in per contract, retained briefly, and every view of it is audited.
- **Supply chain.** Signed, digest-pinned images with SBOM attestations, admitted by Kyverno; pinned third-party
  versions, scanned daily ([stack health](../operations/stack-health.md)).
- **Separation of duties.** Drafting, reviewing and approving are different people, enforced by the registry, and
  configuration-owned entities are written only by the GitOps pipeline.

The November 2026 [security audit](../security/audit-2026-11.md) lists the controls tested and the findings fixed.
