# ADR-0013: Catalog and Connector Conformance

**Status:** Accepted for build. Amended by [ADR-0020](0020-mcp-server-sdk.md): the shipped policy approves one server SDK, and `scaffolds.required` refuses servers that declare no scaffold version.
**Date:** 2026-11-06

## Context

This decision covers what the catalog must know about each MCP
server and tool before the platform can govern them. It covers MS-F03, MS-03, MS-16, MG-F08, MS-F07, MS-F08, MS-O04,
MS-A03, MS-A04, MS-O02, MS-11, MS-F11 and MS-F09. Today:

- **Tools** declare one list of data classes and an optional scope. Nothing says whether a tool writes, whether a
  call can be safely repeated, or what rate suits it. ADR-0012 left three things waiting on this metadata: the action
  axis of the risk assessment, re-tiering when a contract adds a write tool, and the per-tier rule requiring human
  approval for writes.
- **Servers** do not record the SDK, scaffold or MCP protocol revision they are built on. SDK and scaffold versions
  sit on the *agent's* connector list, where nothing checks them, and there is no approved-stack policy.
- **Operations:** servers carry an owner but no runbook or on-call contact, no declared egress, and no per-server
  limits. Every backend gets the gateway's global timeout and payload limits.

This ADR was written during unattended work, under the standing instruction to choose the most secure option that
stays easy to maintain. Each decision states its reason so it can be reviewed.

## Decision

### 1. Tools declare what they do; undeclared means worst case

Each tool declaration gains these fields:

| Field | Meaning |
|---|---|
| `dataClasses` | Every class the tool reads, returns or changes (unchanged) |
| `dataClassesWritten` | The subset of those classes it creates or changes |
| `writes` | Whether it changes state anywhere |
| `idempotent` | Whether repeating a call has no further effect (writes only) |
| `requiredScope` | The downstream scope (now mandatory) |
| `defaultCallsPerMinute` | Rate ceiling when a grant sets none |

- **Control MS-03, enforced by default.** A tool without `writes`, `requiredScope` or an explicit `dataClasses` list
  is refused. In audit mode it is accepted, with an `audit:MS-03` warning. The control can be overridden per server
  under ADR-0011, with an approved exception.
  - *Reason:* this follows the platform's existing pattern for every switchable control, and an exception stays
    visible and time-boxed.
- **Undeclared means worst case.** Tools registered before this ADR keep `writes` unset. Wherever risk is computed,
  an unset `writes` counts as a non-idempotent write.
  - *Reason:* the absence of metadata must never lower risk.
- **Action axis.** The registry now computes the action axis from the tools a contract grants:
  - no writing tool: `read`
  - every writing tool idempotent: `write`
  - any non-idempotent write: `irreversible`

  As with the persona and data axes, the proposer may raise it but never lower it.
- **Re-tiering.** A contract version that adds a writing tool, or a written data class, over the approved contract
  needs a re-tier, as ADR-0012 decision 5 intended.
- **Effective policy.** Each tool in the gateway's catalog view carries `writes`, `idempotent` and
  `dataClassesWritten`. They sit on the tool rather than on each grant, so they have a single source. This gives later
  work packages, such as the per-tier human approval and WP6 inspection, what they need. It does not change gateway
  behaviour today.
- **Rates.** A grant without a rate uses the tool's default rate. Without either, the gateway default applies.

### 2. Servers declare their stack; an approved-stack policy judges it

Each server registration gains a `stack` section:

```yaml
stack:
  sdk: { name: modelcontextprotocol-csharp, version: 2.2.0 }
  scaffold: 1.4.0          # internal template version, if any
  protocolVersion: 2026-07-28
```

The approved-stack policy is a YAML file reviewed in git, `config/approved-stack.yaml` (`Catalog:ApprovedStackPath`):

```yaml
effectiveFrom: 2026-12-01            # the ADR date: servers first registered before it are "legacy"
legacySunset: 2027-06-30             # legacy servers are admitted, flagged, until this date
protocolVersions: [2025-06-18, 2026-07-28]   # revisions the gateways negotiate
sdks:
  - { name: modelcontextprotocol-csharp, minVersion: 2.0.0, supportedUntil: 2027-12-31 }
  - { name: modelcontextprotocol-python, minVersion: 1.9.0 }
scaffolds: { minVersion: 1.2.0 }
```

**Conformance results.** The registry evaluates each server to one of four results:

| Result | Meaning | Effect |
|---|---|---|
| Conforming | Approved SDK at or above its minimum, inside its support window, an approved scaffold, a listed protocol | Routable |
| Legacy | First registered before `effectiveFrom` and not conforming | Routable and flagged until `legacySunset`, then non-conforming |
| Non-conforming | Anything else | Refused at activation, and dropped from the effective policy |
| Protocol refused | A protocol revision the gateways cannot negotiate | Always refused; no exception can admit it |

- **Control MS-16, enforced by default and overridable per server.** It governs the conforming and legacy results.
  A deviation (MS-A04) is an ADR-0011 exception for MS-16, targeting the server, and cited in the registry's controls
  file. The exception carries the deviation ADR reference and its expiry, and it needs separation-of-duties approval.
  - *Reason:* this reuses the exception record, its approval, its confirmation and its reporting instead of adding a
    second deviation mechanism.
- **Re-evaluated at runtime, not only at registration.** The effective policy builder excludes non-conforming servers,
  just as it excludes servers that break the forwarding rule. A server whose SDK leaves its support window, or whose
  legacy period ends, therefore stops being routed without anyone re-registering it.
  - *Reason:* a check that only runs on change goes stale.
- **No policy file.** A deployment without the file has no approved stack, and every server is reported as
  "unevaluated" and routable.
  - *Reason:* a registry adopted without a stack policy must still work (ADR-0011's modularity rule). The
    completeness report lists the gap.
- **Reporting.** `GET /v1/reports/stack-conformance` lists each server with its result, the reasons and the sunset
  dates (MS-A03). `GET /v1/catalog/servers` filters by `sdk`, `sdkVersion` and `scaffoldVersion` (MS-O04).
- **Agent connector fields.** `sdkVersion` and `scaffoldVersion` on the agent's connector list are deprecated. They
  are still accepted but no longer reported, because the server record is the source.

### 3. The stack is signed with the manifest (MG-F08)

A registration may carry a manifest attestation: a detached JWS (ES256 or RS256) over the canonical JSON of the server
key and version, the stack, and every capability's manifest hash.

- **Trusted keys** are public keys in configuration (`Catalog:Attestation:TrustedKeys`, as PEM or a JWKS file).
  - *Reason:* vendor neutral. Any CI system can sign, with no dependency on a signing service.
- **Control MG-F08** decides what an unsigned or wrongly signed registration means:
  - **audit** (the default during migration): it is accepted and reported.
  - **enforce**: activation is refused.
- A **verified signature** marks the server's tools as attested by its build pipeline.

### 4. Operations fields (MS-O02)

Servers gain `runbookUrl` and `onCall`, both optional. The stack conformance report lists active servers missing either.

*Reason:* they are operational, not security controls. Making them mandatory would block adopters without improving
enforcement.

### 5. Declared egress (MS-11, MS-F11)

Servers declare egress as `egress: [{ host, port, cidr? }]`.

- **The `mcp-server-isolation` chart renders it.** Entries with a `cidr` become a standard Kubernetes `NetworkPolicy`
  egress rule. Host-only entries need an FQDN-aware CNI, and render as a `CiliumNetworkPolicy` with `toFQDNs` when
  `networkPolicy.fqdn.enabled` is set.
  - *Reason:* standard Kubernetes cannot match hostnames, and the chart must stay vendor neutral. With FQDN rendering
    off, host-only entries fail the chart's render, rather than silently allowing all egress.
- **The ConfigApplier generates the values.** `--emit-egress-values` writes chart values from `config/servers/*.yaml`,
  so the declaration has one source.

### 6. Per-server bounds (MS-F09)

Servers declare `bounds: { timeoutSeconds, maxResponseBytes, maxItems }`.

- **The policy carries them to the gateway.** Each bound applies only up to the gateway's own `BackendOptions`
  ceiling.
  - *Reason:* a registration must not be able to raise a gateway-wide safety limit.
- **Exceeding a bound** returns a structured `upstream_bound_exceeded` error and sets a span attribute. A payload is
  never truncated, because a partial result is worse than none.

## Consequences

- ADR-0012's action axis, re-tiering on write tools, and the tier rule on writes get their data.
- Every new tool needs `writes` and `requiredScope` while MS-03 is enforced. Existing registrations keep working, and
  are refused only when they are re-registered without the fields.
- **New configuration:**
  - `config/approved-stack.yaml`
  - the registry controls MS-03, MS-16 and MG-F08
  - `Catalog:ApprovedStackPath` and `Catalog:Attestation:TrustedKeys`
  - the server fields `stack`, `runbookUrl`, `onCall`, `egress` and `bounds`
- A standalone gateway is unaffected: its policy file may set the same server fields.
- **Build order, in three slices, each with its own migration:**
  1. Tool metadata, the action axis, re-tiering on writes, and default rates.
  2. Stack declaration, the approved-stack policy, conformance, the report and query, and the attestation signature.
  3. Operations fields, egress and the chart, and per-server bounds in the gateway.

## Implementation status

**Slice 1 (2026-11-06)** is built:

- **Tool metadata:** tools declare `dataClassesWritten`, `writes`, `idempotent` and `defaultCallsPerMinute`.
  - Validation: written classes must be among the tool's data classes, and a read-only tool may not list any.
- **MS-03:** a registry control (`ToolMetadataControl`), enforced by default and overridable per server. It refuses a
  tool without `writes`, a `requiredScope` or an explicit `dataClasses` list, through the API and the ConfigApplier
  alike. The shipped `config/servers/claims-mcp.yaml` declares the fields.
- **Action axis:** computed from the granted tools (`RiskAxisCalculator.ActionOf`), with an unknown or undeclared tool
  counted as `irreversible`. The declared action can only raise it.
- **Re-tiering:** also triggered by a new writing tool or a new written data class.
- **Gateway policy:** the catalog view carries the tool metadata, and a grant without a rate takes the tool's default.
- **Migration:** `ToolMetadata` updates the model only; tools are stored as JSON, so no columns change.

**Slice 2 (2026-11-06)** is built:

- **Stack declaration:** servers declare a `stack` (SDK name and version, scaffold, protocol revision) through the
  API and the ConfigApplier.
- **Approved-stack policy:** `config/approved-stack.yaml` is loaded from `Catalog:ApprovedStackPath` at startup. A
  missing or invalid file stops the registry.
- **Conformance results:** `StackConformanceControl` evaluates each server as conforming, legacy, non-conforming or
  protocol-refused.
  - MS-16 (enforced) refuses a non-conforming server.
  - A protocol revision the gateways cannot negotiate is always refused.
  - MG-F08 (audit by default) refuses an unsigned manifest once enforced.
  - The same rules gate activation and decide whether the effective policy routes the server, so a support window or
    legacy sunset that passes takes effect without re-registration.
  - Re-registering an active server with a new endpoint, capability manifest hash, data classes or writes sends it back
    to Draft, so it is not routed until an approver activates it again (security audit 2026-11).
- **Signing:** a manifest signature is a compact JWS (ES256 or RS256) with `kid`. Its payload holds `server` and
  `digest`, the SHA-256 of the canonical manifest (`ServerManifest`). Trusted keys come from
  `Catalog:Attestation:TrustedKeys:<kid>`. The server response returns `manifestDigest` for signers, and
  `signatureKeyId` once a signature verifies.
- **Reporting:** `GET /v1/reports/stack-conformance` is the report. `GET /v1/catalog/servers` filters by `sdk`,
  `sdkVersion` and `scaffoldVersion`.
- **Migration** `ServerStackConformance`.
- **Not yet built:** the agent connector's `sdkVersion` and `scaffoldVersion` are still accepted; deprecating them is
  left to slice 3.

**Slice 3 (2026-11-06)** is built:

- **Operations:** servers declare `runbookUrl` (HTTPS) and `onCall`. The stack conformance report lists active servers
  missing either (`missingOperations`).
- **Egress:** servers declare `egress` rules, validated, lower-cased and de-duplicated.
  - The `mcp-server-isolation` chart (0.8.0) has an `egress` section, off by default. When on, it denies egress except
    DNS and the listed destinations.
  - Entries with a `cidr` render as a NetworkPolicy, and host-only entries as a `CiliumNetworkPolicy` with `toFQDNs`.
  - Host-only entries without `egress.fqdn.enabled` fail the render.
  - `Registry.ConfigApplier --emit-egress-values <key>` writes the values from `config/servers`.
- **Bounds:** servers declare `bounds` (timeout, response size, item count), and the gateway policy carries them
  (`CatalogServerDto.Bounds`; a standalone policy file can set them too).
  - `ServerBounds` caps each bound at the gateway's `BackendOptions`.
  - A reply over the size or item bound is refused with `upstream_bound_exceeded`, and the span gets
    `mcp.backend.bound_exceeded`. It is not counted as a circuit failure.
  - Timeouts keep `backend_unavailable`.
- **Migration** `ServerOperations`.
- **Not yet built:** removing the deprecated `sdkVersion` and `scaffoldVersion` from agent connectors. They are still
  accepted and ignored by conformance, and will be removed in a later breaking API version.
