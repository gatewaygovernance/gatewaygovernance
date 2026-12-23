# GatewayGovernance

**Governed, auditable AI agents.** GatewayGovernance is a source-available, modular security stack for AI agents:

- every model call and tool call goes through gateways that enforce one policy;
- every agent, tool, model and grant is recorded in a registry;
- every action is audited and observable, end to end.

It is built industry-agnostic. HIPAA, PCI DSS, GLBA, GDPR, SOX and NIST 800-53 are **compliance profiles**
(configuration), not code.

| Component | What it does |
|---|---|
| **MCP gateway** | The one path from agents to MCP servers. It validates two tokens per call, applies per-persona grants, inspects content, pins tool manifests, enforces rate limits, and audits every call |
| **LLM gateway** | The one path from agents to models. OpenAI-compatible, with allowlisted routing and failover, prompt and streaming inspection, content safety, budgets and audit |
| **Registry** | The system of record for agents, sponsors, MCP servers, tools, models, access contracts, risk assessments and identities. It serves the gateways' policy |
| **Guardrail** | Detects regulated data, secrets and prompt injection, and checks content safety, as a library or a shared service |
| **Control plane** | Traces, AI signals, cost, drift, feedback, evaluation, replay and stack health, with a web UI |
| **SDKs and templates** | The approved stacks for building agents and MCP servers, governed by default |

Each component can be deployed on its own, and every control can be switched per environment through configuration
([ADR-0011](docs/adr/0011-control-configuration.md)).

## Get started

| I want to | Start here |
|---|---|
| Understand the design | [Architecture](docs/getting-started/architecture.md) and the [decisions](docs/adr) |
| Build and run it locally | [Local development](docs/getting-started/local-development.md) |
| Deploy the full stack on Azure | [Azure infrastructure](docs/deploy/azure.md), then the [cluster install](docs/deploy/cluster-install.md) |
| Deploy one component | [Partial deployments](docs/deploy/partial.md) and the [standalone MCP gateway](docs/operations/standalone-gateway.md) |
| Deploy on AWS | [AWS status and mapping](docs/deploy/aws.md) |
| Call the APIs | The [API reference](docs/api/README.md), with an OpenAPI description for every service |
| Build an agent or MCP server | [`templates/agent`](templates/agent) and [`templates/mcp-server`](templates/mcp-server) |
| Operate it | [Runbooks](docs/runbooks/README.md) and [stack health](docs/operations/stack-health.md) |

The documentation is also published as a site (`mkdocs serve` locally; see [documentation](docs/contributing/documentation.md)).

```bash
dotnet build McpGateway.slnx && dotnet test McpGateway.slnx     # .NET 10 SDK and Docker
```

## Security

- **No secrets for workloads:** every service, agent and pipeline uses workload identity, and data services accept
  only Entra identities.
- **Deny by default, fail closed:** an unknown agent, tool, model or persona is refused. If policy, audit or
  inspection is unavailable, the call stops.
- **Content-free audit:** the audit record is immutable and never holds a payload.
- **Supply chain:** images are signed and digest-pinned, with SBOM attestations. Kyverno admits them at deploy time.
  Dependencies and images are scanned every day.

Read the [November 2026 security audit](docs/security/audit-2026-11.md). To report a vulnerability, follow
[`SECURITY.md`](SECURITY.md): never in a public issue.

## Status

All planned phases are implemented and tested (more than 1,000 automated tests across 15 suites). The first live
deployment on Azure is next, following the [live test plan](docs/deploy/live-test.md).

| Area | State |
|---|---|
| Registry, contracts and catalog | Done |
| MCP gateway (both MCP protocol eras, identity plugins, inspection, tool composition) | Done |
| LLM gateway, guardrail, content safety | Done |
| Control plane, evaluation harness, stack health | Done |
| Agent and MCP server SDKs, templates, agent identity templates | Done |
| Azure infrastructure as code, cluster install | Done; first live deployment pending |
| AWS | Mapped; infrastructure as code not started |

## Contributing and license

Contributions are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md). GatewayGovernance is licensed under the
[GatewayGovernance Source-Available License 1.0](LICENSE):

| You want to | Allowed for free? |
|---|---|
| Read, evaluate, change or share the code | Yes, under the same license |
| Run it in production for your own organisation, including a business | Yes |
| Build and sell your own agents with the SDKs and templates | Yes |
| Put a modified version into production | Yes, and send the changes back within 30 days |
| Sell it, host it for others, or build a competing product from it | No. You need a commercial license: licensing@gatewaygovernance.ai |

The table is a summary; the [license](LICENSE) is what applies. Because it restricts commercial resale, this is not an
OSI-approved open source license.
