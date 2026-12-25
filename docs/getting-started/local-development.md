# Local development

Everything builds and tests on a workstation with the .NET 10 SDK and Docker. No cloud account is needed.

## Prerequisites

- **.NET SDK 10.0.100 or later** (`global.json` rolls forward to the latest feature band).
- **Docker**, for the local dependencies and for the integration tests. They start PostgreSQL and Redis with
  Testcontainers.
- **Optional:** Python 3 for the policy checks in `build/`, Helm for chart work, and the Azure CLI with Bicep for
  template work.

## Build and test

```bash
dotnet build McpGateway.slnx
dotnet test McpGateway.slnx
```

The solution builds with warnings as errors. Every public type and member needs an XML doc comment (CS1591 is an
error). The integration suites run each service in process (`WebApplicationFactory`) against real PostgreSQL and
Redis containers, with in-process token issuers.

| Suite | Covers |
|---|---|
| `Gateway.IntegrationTests` | The MCP gateway end to end: both protocol eras, identity, policy, inspection, composition, admin plane |
| `LlmGateway.IntegrationTests` | The LLM gateway: routing, streaming inspection, budgets, virtual keys, providers |
| `Registry.Api.IntegrationTests` | The registry API, workflows and separation of duties, against PostgreSQL |
| `Observability.Tests` | Ingestion, search, access audit, evaluation, replay, stack health |
| `*.UnitTests`, `*.Sdk.Tests` | Each library and SDK |

The template solutions have their own tests: `templates/agent` and `templates/mcp-server`.

## Running services locally

`deploy/docker-compose.yml` starts PostgreSQL, Redis and Keycloak. Every port is bound to `127.0.0.1`, and the
credentials are development-only.

```bash
docker compose -f deploy/docker-compose.yml up -d
```

Keycloak imports two realms:

- `mcp-registry`: registry users with each role, the `registry-cli` public client, and the pipeline and gateway
  service accounts.
- `member-portal`: subject tokens for the MCP gateway.

The users and their development passwords are in `deploy/keycloak/realm-*.json`.

Run the registry and the gateway with their `Development` settings:

```bash
dotnet run --project src/Registry/Registry.Api          # http://localhost:5080
dotnet run --project src/Gateway/Gateway.Host           # http://localhost:5090 (admin plane on 5091)
```

In `Development`:

- Services may use plain HTTP and local issuers.
- The gateway allows insecure backends.
- Audit and messaging use Redis Streams.
- The controls file `config/controls/development` lowers the controls a laptop cannot meet (for example MFA on admin
  calls), and the effective-controls report says so.

None of these settings is accepted in `prod`. The services refuse to start with them.

A registry token for a test user:

```bash
curl -s http://localhost:8080/realms/mcp-registry/protocol/openid-connect/token \
  -d grant_type=password -d client_id=registry-cli -d username=editor -d password=<from realm-registry.json> | jq -r .access_token
```

Apply the sample configuration as the pipeline would:

```bash
REGISTRY_TOKEN=<pipeline token> dotnet run --project tools/Registry.ConfigApplier -- --registry-url http://localhost:5080 --config-dir config
```

## See the registry in a browser

`deploy/demo` runs the registry, the control plane and its UI with fictional agents. It needs only Docker, and has its
own database:

```bash
docker compose -f deploy/demo/docker-compose.yml up -d --build
```

Open `https://localhost:8443/registry` after about a minute and sign in as `viewer`, with the development password from
`deploy/keycloak/realm-registry.json`. The certificate is self-signed, so the browser warns first. The pages are
read-only.

To stop it and delete its data: `docker compose -f deploy/demo/docker-compose.yml down -v`.

## Working on the documentation

See [documentation](../contributing/documentation.md). In short: `pip install -r docs/requirements.txt`, then
`mkdocs serve`.

## Load and latency tests

`tests/load` holds the k6 scripts behind the latency evidence in `docs/evidence`. The harnesses
in `tools/*.LoadHarness` host the gateways with stub backends, so the numbers measure the gateway alone.
