# ADR-0020: MCP Server SDK and Connector Scaffold

**Status:** Accepted and built.
**Date:** 2026-11-07

## Context

The stack needs MCP servers (connectors) that each enforce the same security primitives. MS-F10 asks for these to be
implemented once, so that no connector writes its own authentication or authorization:

- protected-resource metadata;
- token validation against the trusted issuers, with audience binding;
- dual-token authorization;
- next-call deny;
- structured denial;
- persona projection;
- audit.

MS-06 and MS-F01 ask for a scaffold that carries them, with tests and a pipeline. MS-I01 and MS-G01 allow one approved
stack only. The gateway and the registry already enforce their side (ADR-0002, ADR-0013); this ADR is the connector's
side.

The stack was chosen by the owner: .NET 10, the platform's own stack, so the SDK reuses `Platform.Identity`,
`Platform.Policy.Client`, `Platform.Audit` and `Platform.Observability` instead of copying them. The rest was decided
during unattended work, under the standing instruction to choose the most secure option that stays easy to maintain.

## Decision

### 1. One stack: `McpServer.Sdk` over the official C# MCP SDK

- **Packages:**
  - `src/McpServer/McpServer.Sdk` wraps `ModelContextProtocol.AspNetCore` 2.2.
  - `McpServer.Sdk.Testing` is the test kit.
  - `templates/mcp-server` is the scaffold, and it is also the reference connector.
- **Approved stack:** `config/approved-stack.yaml` now lists `modelcontextprotocol-csharp` 2.2.0 or later as the only
  server SDK.
  - The new `scaffolds.required: true` refuses a server that declares no scaffold version (MS-06).
  - The scaffold version is the SDK's version.
  - Another SDK, another language, or a server built outside the scaffold needs a deviation ADR (MS-G01), recorded as
    an MS-16 exception.
  - *Reason:* one stack is what MS-I01 asks for. Requiring the scaffold turns MS-06 into a registry check rather than
    a convention.
- **Agents keep their own list.** The agent SDK list (`agentSdks`) is unchanged: agents on other SDKs reach these
  connectors through the gateway, never through a second scaffold variant (MS-06).
- **A connector is short:**
  - `builder.AddSecureMcpServer().WithGovernedTools<T>()`;
  - `app.MapSecureMcpServer()`;
  - its tools and its upstream clients.

  There is no switch for any primitive.

### 2. Every request is guarded before connector code runs

`McpCallGuard` is middleware in front of the MCP endpoint. It runs after routing and guards every endpoint `MapMcp`
maps (endpoint metadata, not a path comparison), so every path variant the router accepts, such as `/MCP` or `/mcp/`,
is guarded. Each step refuses the request if its check fails.

1. **Gateway channel (MS-05):** the client certificate's SHA-256 thumbprint must be one of the gateway's.
   - Behind a TLS-terminating sidecar, the certificate is read from the last hop of `X-Forwarded-Client-Cert`, parsed
     with quote-aware splitting, and only from a loopback peer (the sidecar). The connector should also listen on
     127.0.0.1 where the mesh forwards to localhost.
   - Kestrel requires a client certificate and trusts by the pin, so the gateway's private CA need not be in the
     machine store.
   - Turning the check off is allowed only in the Development environment.
2. **Tokens:** read according to the server's forwarding strategy (ADR-0002).

   | Strategy | Person | Agent | Scopes from |
   |---|---|---|---|
   | `token-exchange` (default) | The audience-bound token in `Authorization`, checked by an explicit `aud` test | `X-Agent-Principal`, trusted only because of step 1 | The person's token |
   | `passthrough-mtls` | `X-Subject-Token` | The actor token in `Authorization` | The agent's token |

   - Both are validated by `Platform.Identity` against `IdentityProviders`, the HI-04 issuer set. Only built-in
     provider types are accepted: connectors cannot load identity plugins.
   - Under token exchange, startup requires every provider trusted for people to accept exactly this server's audience
     (MS-01).
   - Under token exchange, when the exchanged token names its actor (`act.sub`, else `azp`), `X-Agent-Principal` must
     equal it; otherwise the call is refused as `token_invalid`.
3. **Authorization (`ToolAuthorizer`, MS-02):** for a `tools/call`, the connector reads the agent's effective policy
   from the registry itself, through the platform policy cache. It never relies on the gateway's decision. The call is
   allowed only when all of these hold:

   | Check | Refusal |
   |---|---|
   | The agent is registered | `agent_not_registered` |
   | The agent is registered for this environment | `environment_mismatch` |
   | The agent is active | `agent_not_active` |
   | The agent's identity is active | `identity_not_active` |
   | No suspension or denial is in force in the platform enforcement store (next-call deny, EP-01) | `agent_denied` |
   | The tool is attested in this server's catalog entry | `not_granted` |
   | The tool's pinned hash and scope match the running definition (MS-08) | `manifest_mismatch`, until the server is registered again |
   | The person's persona holds a live, unexpired grant for the tool | `not_granted` |
   | The token carries the tool's scope (MS-10) | `scope_insufficient` |
   | The tool's own rate limit per agent is not exhausted (MS-10) | 429 `rate_limited` |

4. **Tool listing:** `tools/list` shows only the tools the caller could call. A token without the scopes sees an empty
   list.
5. **Structured denial (MS-F06):** a refusal is a JSON-RPC error whose `data` holds `reason` and `class`, using the
   gateway's codes and class names.
   - 401 carries a `WWW-Authenticate` challenge with `resource_metadata`.
   - 429 carries `Retry-After`.
   - Every refusal is audited.
6. **Fail closed:** the call is refused when any of these cannot be reached or confirmed:
   - the registry (once the cache has expired);
   - issuer metadata;
   - audit.

Provider-wide EB-02 scope lists are optional on a connector. Every call requires its tool's scope, which is stricter.

### 3. Tools declare their governance in code; the manifest is generated

- **`[ToolGovernance]` on every tool:**
  - data classes;
  - required scope;
  - writes and idempotent flags;
  - calls per minute;
  - written data classes;
  - an `Example` input.
- **Startup checks:** `ToolCatalog` stops the connector when any tool lacks one of these:
  - its governance;
  - an explicit name;
  - a description;
  - structured output;
  - a record result type: not a collection, `object`, JSON value or hand-built `CallToolResult`, and with no
    `object`, `JsonElement`, `JsonNode`, `[JsonExtensionData]` or polymorphic member anywhere in its graph, since
    projection and de-identification could not see what those carry.
- **The manifest (MS-F03):** `--write-manifest` renders `config/servers/{key}.yaml` from the code. It contains the
  schemas, the governance, the owner, runbook and on-call (MS-O02), and the stack.
  - `--check-manifest` fails the pipeline when the committed copy differs from the code.
  - New and changed tools register as pending, so they wait for the registry's review.
  - *Reason:* the catalog and the code cannot disagree, and a tool change cannot skip re-registration (MS-08).

### 4. Persona projection inside the connector (MS-04)

- **Marking fields:** a result property marked `[VisibleTo("persona")]` or `[VisibleTo(Audience = "internal")]` reaches
  only those viewers.
- **Removal:** the projector removes the property for everyone else, at any depth (nested objects, collection items),
  before the result leaves the connector. The text content is rewritten from the projected result, so no unprojected
  copy remains. An error result, or an exception from the tool, leaves only as a fixed message with no structured
  content, since its text is never projected.
- **Audience:** comes from the policy's persona record. A persona the policy does not describe is treated as external.
- **Output schema:** projected properties are removed from `required`, so a projected result still passes the gateway's
  schema check.
- *Reason:* the registry requires grants to acknowledge exactly a tool's data classes, so minimum-necessary projection
  per persona belongs to the connector, which knows its fields. The rules are in code, reviewed with the tool.

### 5. Audit, logs and telemetry

- **Audit (MS-07):** the new `mcp-server.call` event in `audit-event.v1` records one event per call:
  - agent id and principal;
  - the person and the persona;
  - tool, data classes and sensitive categories;
  - decision and reason;
  - how many fields projection removed;
  - time in the connector and upstream;
  - the trace id.

  The schema has no field for arguments or results. The sink is fail-closed, and readiness reports it.
- **Logs (MS-12):**
  - Platform log redaction is forced on. Setting `Telemetry:RedactLogs=false` stops startup.
  - The SDK never logs arguments or results.
  - `Sensitive<T>` keeps regulated values out of strings: its text form is always `[REDACTED]`, while it serializes
    as the value toward domain systems.
- **Traces (MS-I05):** the tool span continues the gateway's `traceparent`. Its attributes are the OpenTelemetry GenAI
  tool name and the `mcp_server.*` attributes:
  - agent and persona;
  - the person's pseudonym (never the identifier);
  - data classes;
  - whether the tool touches sensitive data;
  - decision, reason and outcome class;
  - upstream time;
  - how many fields projection removed.

  Export uses OTLP only.
- **Metrics (MS-O03):** the golden signals are calls by outcome class, duration, upstream duration and calls in
  progress. `/healthz` and `/readyz` are mapped.
- **Upstream (MS-N01, MS-I02, MS-N06):** `AddUpstream<T>` adds the standard resilience policies and trace propagation.
  It also records upstream time, and marks a 5xx or a transport failure, so the outcome is classed `upstream`.
- **Stateless:** the MCP transport runs stateless (streamable HTTP), so any replica serves any call.

### 6. The release gate and the test kit

- **Conformance scan (MS-F10, MS-G01, MS-I02, MS-14):** `ConnectorConformance` scans the connector assembly and fails
  it for:
  - references to token-validation or authentication libraries;
  - types that implement authentication or authorization handlers;
  - database clients;
  - cache clients;
  - a second MCP SDK;
  - a tool without an example (MS-I06).

  The scan runs as `--check-conformance` and as a scaffold test.
- **Test kit (MS-06, "tests as SDK primitives"):** `ConnectorTestHost<Program>` hosts the connector as deployed, with:
  - an in-process issuer for people, and one for agents (passthrough);
  - an in-memory registry;
  - the gateway's client certificate;
  - in-memory audit.
- **Contract verification (MS-I06):** `ContractVerifier` lists the tools and calls each one with its example, under the
  harness identity. It runs against a deployed connector or in-process.
- **Scaffold tests:** they pass on a fresh clone and are the gate.

### 7. The scaffold

`templates/mcp-server` is a `dotnet new` template (`secure-mcp-connector`) with:

- the reference connector (`claim_status`);
- its tests;
- the generated manifest;
- `build/gates.sh`, the single list of gates, called by both the GitHub workflow and `azure-pipelines.yml` (MS-I03,
  MS-I07):
  - build and test;
  - manifest drift;
  - the conformance scan;
  - vulnerable packages;
  - a CycloneDX SBOM;
  - a gitleaks secret scan.
- a chiseled, non-root image that is scanned, pushed by digest, signed and SBOM-attested (MS-13);
- `deploy/values.yaml` for the platform-service chart (MS-I04, MS-N03):
  - three replicas, autoscaling to nine;
  - ingress from the gateway only.
- `deploy/isolation.yaml` for the mcp-server-isolation chart (MS-05, MS-11);
- `nuget.config` mapping `McpServer.*` and `Platform.*` to the platform feed only, against dependency confusion;
- the onboarding guide (MS-O01).

Inside this repository the template builds the SDK from source and is part of the solution, so CI proves the scaffold
passes its own gates. `build/pack-sdk.sh` packs the SDK with the Platform libraries it depends on.

### 8. Governed prompts and resources (MS-F05)

Added 2026-11-08. A connector can serve read-only context beside its tools:
`.WithGovernedPrompts<T>()` and `.WithGovernedResources<T>()`, over the MCP SDK's own `[McpServerPrompt]` and
`[McpServerResource]`.

- **Governance:** each one carries `[ContextGovernance]`: its data classes, the scope a caller needs, and its own rate
  limit. Startup stops when one lacks governance, an explicit name or a description, or when a resource template is
  not one the gateway can check (simple `{name}` variables only, ADR-0010). It also stops when two resource templates
  can match the same URI, and a read runs only when the resource the MCP SDK dispatches to is the one authorized.
- **One authorization path:** the authorizer (now `CapabilityAuthorizer`) treats tools, prompts and resources alike. A
  `prompts/get` or `resources/read` is allowed only when all of these hold:
  - the agent passes the same checks as for a tool (registered, in this environment, active, not denied);
  - the capability is attested in this server's catalog entry, with a matching pinned hash and scope;
  - the persona holds a live grant of that kind;
  - the token carries the scope;
  - the rate limit is not exhausted.
- **Listing:** `prompts/list`, `resources/list` and `resources/templates/list` show only what the caller could use.
- **Audit and traces:** each request is audited (`mcp-server.call` with its method) and traced like a tool call. A
  resource is named by its registered name, never by its URI, which can carry identifiers.
- **Manifest:** `--write-manifest` writes the prompts and resources in the registry's format, so they register and
  are reviewed like tools.
- **Content:** prompts and resources are reference context. A prompt's arguments are checked against a closed list
  before they reach its text, and the gateway inspects what is rendered and read. Anything about a person is a tool,
  where projection and de-identification apply: startup refuses a prompt or resource declaring a data class that any
  `[Identifier]` on the connector uses.
- **Reference connector:** the scaffold now serves `explain_claim_status` and the claim status code table, as one
  static resource and one template.

### 9. De-identification by default (GR-07)

Added 2026-11-08.

- **Marking identifiers:** a result property marked `[Identifier("<data class>")]` is a direct identifier of a person
  (a member id, name, date of birth or address).
- **Default:** the connector removes it, at any depth, before the result leaves, so a non-PHI agent receives
  de-identified data without any code in the tool.
- **Re-identification** needs both of these:
  - **a PHI-class scope:** the token carries the connector's `ReidentificationScope`. The identity provider issues it
    only to PHI-tier agents and personas. When it is unset, no caller re-identifies.
  - **a persona contract:** the identifier's data class must be among the tool's declared data classes, which startup
    checks. Every grant for the tool must then acknowledge that class, so the contract records that the persona may
    receive it.
- **Schema:** identifiers are removed from the output schema's `required`, as projected properties are.
- **Audit:** `observedDataClasses` lists the data classes that left the connector. An identifier's class is there only
  when the caller re-identified. The count of removed properties includes de-identified ones.
- **Spans:** they carry `mcp_server.deidentification.removed` and `mcp_server.reidentified`.
- *Reason:* the connector knows which fields identify a person, so de-identification belongs beside projection, as
  rules reviewed with the tool. The default is the safe one, and widening it takes a scope the identity provider
  controls and a grant the registry records.

## Consequences

- **New items:**
  - projects: `McpServer.Sdk`, `McpServer.Sdk.Testing` and `templates/mcp-server`;
  - audit event: `mcp-server.call`;
  - registry setting: `scaffolds.required`.
- **Changed behaviour:**
  - the shipped approved-stack policy now approves one server SDK, and refuses servers without a scaffold version once
    MS-16 applies;
  - servers registered before `effectiveFrom` stay legacy until `legacySunset`.
- **Changed (2026-11-08):** `ToolAuthorizer` became `CapabilityAuthorizer`, `McpCall` carries any capability, and
  `ResultProjector.Project` returns counts by rule and takes the re-identification decision.
- **Not covered yet:**
  - **A result cache (MS-14):** the SDK offers none and the scan refuses cache clients. A connector that must cache
    needs a deviation ADR and an encrypted, per-subject cache that the platform does not provide yet.
  - **The first domain connector (MS-F04)** and the existing-connector inventory (MS-A02): adoption work for the
    agent teams.
  - **Environment-only evidence:** p99 and p95 latency under load (MS-N01, MS-N05), availability (MS-N02), scale to
    three times steady state (MS-N03) and the pod-kill test (MS-N06) need a deployed environment.

## Verification

| Req | Verification |
|---|---|
| MS-01 | `AuthenticationTests`: metadata publishes the audience, issuers and scopes; a token for another audience is refused; an expired token is refused; every routed path variant is guarded (`PathVariants_AreGuarded`) |
| MS-02 | `AuthenticationTests.EachTokenAlone_IsRefused`, `Passthrough_ValidatesBothTokens`; `AuthorizationTests.PersonasWithoutAGrant_AreRefused` |
| MS-04 | `ClaimsStatusConnectorTests.Results_AreProjectedPerPersona`; `PrimitiveTests.Projection_ReachesEveryDepth`, `Schemas_StopRequiringProjectedProperties`, `UngovernedTools_StopStartup` (opaque, extension-data, polymorphic and hand-built results); `CallTests.OutputSchemas_DoNotRequireProjectedFields`, `ErrorResults_CarryOnlyAFixedMessage` |
| MS-05 | `ClaimsStatusConnectorTests.DirectCalls_AreRefused`; `AuthenticationTests.RequestsNotFromTheGateway_AreRefused`; `PrimitiveTests.ForwardedCertificates_ArePinned`, `InsecureChannelSettings_AreRefused` |
| MS-06, MS-F10 | `ClaimsStatusConnectorTests.Connector_ConformsToTheScaffold`; `PrimitiveTests.ConformanceScan_FindsOwnAuthorization`; `StackConformanceTests.RequiredScaffolds_MustBeDeclared` |
| MS-07 | `CallTests.Calls_AreAuditedWithoutContent`; `ClaimsStatusConnectorTests.Calls_AreAuditedWithoutContent` |
| MS-08 | `ClaimsStatusConnectorTests.Manifest_MatchesTheCode`; `AuthorizationTests.ToolsThatDifferFromTheirRegistration_AreRefused` |
| MS-10 | `AuthorizationTests.TokensWithoutTheToolScope_SeeNothingAndAreRefused`, `ToolLimits_ReturnRateLimited`; `PrimitiveTests.UngovernedTools_StopStartup` |
| MS-12 | `PrimitiveTests.LogRedaction_CannotBeTurnedOff`, `SensitiveValues_NeverPrint` |
| MS-F06 | `PrimitiveTests.EveryReason_HasAClass`; every refusal test checks `data.reason` and `data.class` |
| MS-F10 next-call deny | `AuthorizationTests.SuspendedAgents_AreDeniedOnTheNextCall`, `AgentsThatMayNotAct_AreRefused`, `UnavailableContracts_FailClosed` |
| MS-I05 | `CallTests.Calls_AreTraced` (trace continued from `traceparent`, control-plane attributes) |
| MS-I06 | `ClaimsStatusConnectorTests.EveryTool_PassesContractVerification` |
| MS-F05 | `ContextTests.PromptsAndResources_AreServedAndAudited`, `UngrantedContext_IsHiddenAndRefused`, `ContextScopes_AreRequired`; `PrimitiveTests.UngovernedPrompts_StopStartup`, `UncheckableResourceTemplates_StopStartup`, `OverlappingResourceTemplates_StopStartup`; `ClaimsStatusConnectorTests.Manifest_MatchesTheCode` |
| GR-07 | `ContextTests.Identifiers_LeaveOnlyWhenReidentified`; `PrimitiveTests.Identifiers_AreRemovedUnlessReidentified`, `Identifiers_NeedTheirDataClassOnTheTool`, `IdentifyingContext_StopsStartup`; `CallTests.Calls_AreAuditedWithoutContent` |
| MS-F01, MS-I03, MS-I07, MS-13 | CI runs the scaffold's tests, `--check-manifest` and `--check-conformance`, and lints its deployment values; `build/gates.sh` in the scaffold |
