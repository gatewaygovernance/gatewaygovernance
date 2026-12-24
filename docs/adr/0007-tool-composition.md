# ADR-0007: Tool Composition: Isolated Backend Sessions, In-Band Manifest Verification

**Status:** Accepted for build.
**Date:** 2026-10-03

## Context

- **MG-F04:** one agent connection must reach tools on many MCP servers.
- **Plan item 5.3:** suggested pooling backend sessions.
- **Plan item 5.6 (C7):** requires detecting servers that change a tool's description or schema after it was reviewed and pinned (a "rug pull"). Such a change can instruct the model to misuse other tools or leak data.

## Decision

1. **One backend session per agent session, server and subject; never shared across agents or people.**
   - MCP sessions can hold per-caller state on the server, so sharing one session across agents could mix users' contexts.
   - Several people can act through one agent session, so legacy backend sessions are also keyed by a hash of the subject's issuer and subject.
   - "Pooling" means persistent HTTP connections (SocketsHttpHandler) and per-agent-session backend sessions kept in the distributed session store. A lost backend session is re-initialized once.
2. **Per-server circuit breaker.**
   - After `CircuitFailureThreshold` consecutive transport failures, a server's tools fail fast with `backend_unavailable` for `CircuitOpenDuration`.
   - Other servers are unaffected.
   - Tool calls are never retried automatically, because they may not be idempotent.
3. **Discovery comes from the pinned catalog.** `tools/list` is answered from the registry's catalog in the cached policy, never from live backends. A connector restart cannot change the agent's view (MG-F07), and agents see only screened descriptions.
4. **In-band manifest verification.**
   - Before routing a call, the gateway checks that the server advertises the tool exactly as pinned: it compares the canonical-JSON SHA-256 of name, description and schemas (`Platform.Security.Manifests`, shared with the registry).
   - The server's `tools/list` runs inside the caller's session, with the caller's credentials, because backends may require them. No gateway-wide credential is needed.
   - The verdict is shared fleet-wide (Redis) for `ManifestVerificationTtl`, keyed by a fingerprint of the server version and pinned hashes, so re-registration starts fresh.
   - A changed or missing tool is refused (`manifest_mismatch`) and withheld from `tools/list`.
   - The gateway also publishes `tool-manifest-mismatch`. The registry then withdraws the tool's attestation (audited, raising `catalog-changed`), so every gateway stops exposing it until the server is re-registered and the tool re-attested.
5. **Schema validation in both directions.**
   - Arguments are validated against the registered input schema before forwarding (`schema_violation`, locations only).
   - Structured results are validated against the output schema before inspection. A tool that declares an output schema must return `structuredContent`.
   - Schemas cannot fetch remote `$ref`s.
6. **Results are rebuilt before inspection.** Tool results keep only `content`, `structuredContent` and `isError`, and each content block only its defined fields; `_meta`, icons and unknown fields are dropped. Every text-bearing field is inspected, including resource links, embedded resources, text blobs (decoded; one that does not decode fails closed) and structured numbers and keys. Backend error messages are replaced with a generic message per code. A tool name containing `__` is never exposed, so it cannot pass for another server's prefixed name.
7. **Transformations are deferred.** Payload transformation (field mapping, version adaptation; MG-F05) is deferred until a migrating connector needs it. Validation covers the safety requirement.

## Consequences

- The first call per server per verification period pays one extra `tools/list` round trip. Fan-out p99 stays at 2.5 ms ([evidence](../evidence/mcp-gateway-latency.md)).
- A server that legitimately changes a tool must be re-registered through the GitOps pipeline before agents can use the changed tool. This is intended: changes to what models read about tools are reviewed.
- A server that has never been verified shows its catalog tools until the first call verifies it. Calls are always verified before forwarding.
