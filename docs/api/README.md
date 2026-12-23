# API reference

GatewayGovernance has five HTTP APIs. Each publishes an OpenAPI 3.1 description in [`openapi/`](openapi). The
description is generated from the service's endpoints, and a test in each service fails when the published file no
longer matches the code. The documentation site renders each description as an interactive reference.

| API | Guide | Reference | Who calls it |
|---|---|---|---|
| MCP gateway | [MCP gateway](mcp-gateway.md) | [interactive](reference/mcp-gateway.html), [OpenAPI](openapi/mcp-gateway.json) | Agents, through MCP clients; operators on the admin port |
| LLM gateway | [LLM gateway](llm-gateway.md) | [interactive](reference/llm-gateway.html), [OpenAPI](openapi/llm-gateway.json) | Agents, with OpenAI-compatible SDKs; operators on the admin port |
| Registry | [Registry](registry.md) | [interactive](reference/registry.html), [OpenAPI](openapi/registry.json) | Sponsors, approvers, reviewers, the GitOps pipeline, the gateways, agents |
| Control plane | [Control plane](control-plane.md) | [interactive](reference/control-plane.html), [OpenAPI](openapi/control-plane.json) | The collector, the control-plane UI, operators, scanners |
| Guardrail | [Guardrail](guardrail.md) | [interactive](reference/guardrail.html), [OpenAPI](openapi/guardrail.json) | The MCP and LLM gateways (service mode) |

The interactive references are rendered on the documentation site; in the repository, use the OpenAPI files.

Shared contracts:

- [Error contract](error-contract.md): HTTP status, JSON-RPC codes and the `reason` values every component uses.
- [Audit schema](audit-schema.md): the content-free audit events every component writes.

## Authentication

Every API is a resource server for OAuth 2.0 bearer tokens. No API accepts API keys, except the LLM gateway's
virtual keys. Those are opaque `mcpk_` keys, checked against the registry on each call (cached for at most a
minute).

- **Audience:** each API accepts only tokens issued for it. A token for the MCP gateway is refused by the LLM gateway,
  and the reverse. The audiences are set in each service's identity configuration. The reference deployment's
  defaults come from [`entra.bicep`](../../deploy/azure/platform/entra.bicep):

  | API | Audience (Entra) | Admin plane audience |
  |---|---|---|
  | MCP gateway | `api://mcp-gateway` | `api://mcp-gateway-admin` |
  | LLM gateway | `api://llm-gateway` | `api://llm-gateway-admin` |
  | Registry | `api://mcp-registry` | |
  | Control plane | `api://mcp-observability` | |
  | Guardrail | `api://mcp-guardrail` | |

- **Entra token audience:** Entra v2 access tokens carry the API's application (client) id as `aud`, not the
  `api://` URI. Clients request `api://<audience>/.default`; services validate the client id (`install-cluster.sh`
  configures it from `entra.bicep`'s `appIds` output).
- **Roles:** authorization uses the token's `roles` claim (Entra app roles, or the equivalent claim from another
  identity provider). Each operation in a description names the policy it needs, and each guide maps policies to
  roles.
- **People and workloads:** human roles also need multi-factor authentication where noted. The token's `amr` claim
  must show it (controls admin-mfa and RG-S05).
- **Two tokens on agent traffic:** an agent calls the gateways with its own workload token in `Authorization`. It
  also passes the signed-in person's token in `X-Subject-Token`. Both are validated, and both identities are audited
  ([ADR-0002](../adr/0002-token-forwarding-and-mtls.md)).

## Conventions

- **Versioning:** a major version is part of the path (`/v1/...`). Adding a field or an operation is not a breaking
  change; clients must ignore fields they do not know. A breaking change gets a new path version, and the old one
  keeps running for at least one release.
- **Errors:** responses follow [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem details with a `reason`
  extension, as described in the [error contract](error-contract.md). A request that is refused never echoes
  submitted content.
- **Transport:** every listener serves TLS, including inside the cluster
  ([in-cluster transport](../operations/in-cluster-transport.md)).
- **Admin planes** answer only on their own port (8081), never on the data-plane port. Their Service is reachable
  only from the operations network.

## Viewing and serving the descriptions

- **Preview** with the documentation site (`mkdocs serve`, see [Documentation](../contributing/documentation.md)), or
  on its own:

  ```bash
  npx @redocly/cli preview-docs docs/api/openapi/registry.json
  ```

- **Serve from a running service** by setting `OpenApi__Enabled=true`. The service then serves `/openapi/v1.json`.
  This is off by default, so production does not advertise its surface.
- **Regenerate** the published files after an intended API change, and commit them with it:

  ```bash
  UPDATE_OPENAPI=1 dotnet test --filter "FullyQualifiedName~PublishedDescription"
  ```
