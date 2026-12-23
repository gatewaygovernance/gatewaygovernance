# Secure MCP connector

The scaffold for MCP servers (connectors), built on `McpServer.Sdk` ([ADR-0020](../../docs/adr/0020-mcp-server-sdk.md)).
A connector contains tools and calls to its domain system's API, nothing else. The SDK does the rest, and a connector
cannot turn any of it off:

- **Gateway only:** a request without the gateway's client certificate is refused.
- **Tokens:** validated against the trusted issuers and bound to this server's audience. The SDK publishes the
  protected-resource metadata.
- **Authorization on every call:** the agent must be registered and active, and not suspended. The person's persona
  must hold a grant for the tool, and the token must carry the tool's scope.
- **Rate limits:** each tool has its own limit per agent.
- **Projection:** fields are removed per persona before the result leaves the connector.
- **Audit:** every call is audited without its content, and calls are refused while audit is down.
- **Logs:** log redaction is always on.
- **Telemetry:** OpenTelemetry spans and golden-signal metrics.
- **Probes:** health and readiness endpoints.
- **No session state:** pods are stateless, so any pod can serve any call.

This guide is enough to build and ship a connector without help from the platform team (MS-O01).

## 1. Create the repository

```bash
dotnet new install <path-or-package>/templates/mcp-server
dotnet new secure-mcp-connector -n ClaimsStatus -o claims-status-mcp
```

Then:

1. Set the platform package feed in `nuget.config`.
2. Run `bash build/gates.sh`. It passes with no code changes.

## 2. Describe the connector

`src/<Name>/appsettings.json`, section `McpServer`:

| Setting | What it is |
|---|---|
| `Key` | Catalog key, e.g. `claims-status-mcp` |
| `Name`, `Version` | Display name and semantic version |
| `OwnerEmail`, `RunbookUrl`, `OnCall` | Owner, runbook and on-call rota, recorded in the registry (MS-O02) |
| `Endpoint` | URL the gateway calls |
| `Audience` | This server's token audience, e.g. `api://claims-status-mcp` |
| `Environment` | `prod`, or the environment name |
| `Forwarding` | `token-exchange` (default) or `passthrough-mtls` (needs a registered exception for regulated data) |

Everything else is set per environment in the deployment values:

- `IdentityProviders`: the issuers trusted for people. Each one accepts this audience only.
- `Registry`
- `State`
- `Audit`
- `McpServer:Gateway:Thumbprints`: the gateway's client certificate.

Nothing secret goes in the repository (MS-15). Secrets are mounted from the secret store and read at run time.

## 3. Write a tool

```csharp
[McpServerTool(Name = "claim_status", UseStructuredContent = true, ReadOnly = true, Idempotent = true)]
[Description("Returns the adjudication status and amounts of one pharmacy claim.")]
[ToolGovernance(["claims"], "claims.read", writes: false, idempotent: true, callsPerMinute: 60,
    Example = """{"claimId":"CLM00012345"}""")]
public async Task<ClaimStatus> GetStatusAsync(string claimId, CancellationToken cancellationToken) { ... }
```

### What every tool must declare

The connector does not start if any of these is missing:

- an explicit `Name`;
- a description;
- structured output (`UseStructuredContent = true`) returning a record type;
- `[ToolGovernance]`, which records:
  - the data classes the tool reads;
  - the scope it requires;
  - whether it writes, and whether it is idempotent;
  - its rate limit;
  - an `Example` input.

### Projection by persona

Mark a field that only some personas may see with `[VisibleTo("persona")]` or `[VisibleTo(Audience = "internal")]`.
Everyone else receives the result without it.

### Identifiers are removed by default

Mark a field that identifies a person (a member id, name, date of birth or address) with
`[Identifier("<data class>")]`, and list that data class in the tool's `[ToolGovernance]`. The SDK removes the field
unless the caller's token carries the connector's `McpServer:ReidentificationScope`, a PHI-class scope the identity
provider issues only to PHI-tier agents and personas (GR-07). The audit's `observedDataClasses` records whether
identifiers left.

### Prompts and resources

Read-only context goes in `[McpServerPrompt]` and `[McpServerResource]` methods on a type registered with
`.WithGovernedPrompts<T>()` or `.WithGovernedResources<T>()`. Each method needs an explicit name, a `[Description]` and
`[ContextGovernance(dataClasses, requiredScope, callsPerMinute)]` (MS-F05).

- **Resource URIs:** a static URI, or a template with simple `{name}` variables, one path segment each.
- **Prompt arguments:** check them against a closed list before they reach the text.
- **No personal data:** keep data about a person in tools, where projection and de-identification apply.

The manifest lists prompts and resources, and the registry reviews them like tools.

### Domain systems

- **Reach them through their service API.** Use `services.AddUpstream<TClient>(baseAddress)`, which applies the
  standard timeouts, retries and circuit breaker, and reports upstream time separately.
- **No direct database access, and no caching of results.** The release gate fails either one (MS-I02, MS-14).
- **Wrap regulated values in `Sensitive<T>`.** Its text form is always `[REDACTED]`, so the value cannot reach a log
  line, an exception message or a span (MS-12).
- **Do not log arguments or results.**

## 4. Test

`tests/<Name>.Tests` hosts the connector in-process with `ConnectorTestHost<Program>`, which provides:

- a person issuer;
- an in-memory registry;
- the gateway's certificate;
- captured audit.

The shipped tests are the release gate. Keep them, and add your own for each tool.

| Test | What it proves |
|---|---|
| `Connector_ConformsToTheScaffold` | The connector has none of the following (MS-F10, MS-G01, MS-I02, MS-14): its own authentication or token validation, database or cache clients, or a second MCP SDK |
| `Manifest_MatchesTheCode` | The committed registration matches the code (MS-08) |
| `EveryTool_PassesContractVerification` | Every tool runs through the production path with its example (MS-I06) |
| `Results_AreProjectedPerPersona` | Each persona receives only its fields (MS-04) |
| `DirectCalls_AreRefused` | A call that does not come from the gateway is refused (MS-05) |
| `Calls_AreAuditedWithoutContent` | Audit records the identities and data classes, never the content (MS-07) |

## 5. Register

Regenerate the registration whenever a tool changes:

```bash
dotnet run --project src/<Name> -- --write-manifest manifest/server.yaml
```

Then:

1. Submit `manifest/server.yaml` to the GitOps configuration repository as `config/servers/<key>.yaml`.
2. The registry reviews it and attests the tools.
3. An access contract grants them to personas.

A changed tool definition stops working until it is registered again: the connector refuses to run a tool whose
definition differs from the pinned one, and so does the gateway (MS-08).

## 6. Ship

`build/gates.sh` holds every gate and runs in both pipelines (`.github/workflows/connector.yml` and
`azure-pipelines.yml`):

- build and tests;
- manifest drift;
- the conformance scan;
- vulnerable packages;
- an SBOM;
- a secret scan.

On the main branch the pipeline also:

1. builds the image (chiseled, non-root);
2. scans it;
3. pushes it by digest;
4. signs it and attaches the SBOM.

Deploy with the platform-service chart (`deploy/values.yaml`) and the mcp-server-isolation chart
(`deploy/isolation.yaml`):

- **Gateway only:** the gateway is the only source of traffic (MS-05).
- **Egress:** limited to the registered destinations (MS-11).
- **Replicas:** three at rest, scaling to nine (MS-N03).

## Non-production data

Non-production environments use masked or synthetic data only (MS-N04). A non-production connector points its
`Upstream` settings at the domain system's test instance, never at production.
