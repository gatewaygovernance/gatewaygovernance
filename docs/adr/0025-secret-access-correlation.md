# ADR-0025: Secret Access Correlated to Agent and Trace

**Status:** Accepted and built.
**Date:** 2026-11-08

## Context

SC-03 asks that secret access be audit-logged and correlated to the agent identity and the trace id. The test is to
query the access log for one agent.

The setup it has to work with:

- **Agents hold no secrets (ID-02).** Every secret the platform uses is a platform credential
  ([credential inventory](../operations/credential-inventory.md)): a connection string, a key, or a third-party
  credential the MCP gateway injects for an agent (ID-07).
- **Key Vault logs who read which secret, and when.** It does not know which agent's call the read served.
- **The gateway knows the agent and the trace of every call.** Until now its audit event did not say which injected
  credential the call used.

The work was done unattended, under the standing instruction to choose the most secure option that stays easy to
maintain.

## Decision

### 1. The gateway's audit event names the injected credential

- **What is recorded:** when the MCP gateway injects a third-party credential, its `mcp.request` audit event carries
  `credentialKind: gateway-injected` and `credentialId`, the secret reference.
- **What is not:** the value is never recorded.
- **What it links:** the call's agent, persona and trace id now name the secret it used.

### 2. Key Vault access reaches the audit store

- **Diagnostic setting:** `deploy/azure/audit/keyvault-diagnostics.bicep` adds one to each vault that holds a
  platform or injected credential. It sends Key Vault's `AuditEvent` log to the audit store.
- **Delivery:** Azure Monitor sends diagnostics to Event Hubs only with an authorization rule. The diagnostics
  therefore get a namespace of their own, with one send-only rule, and the audit namespace keeps local
  authentication off. ADX reads the hub with its managed identity.
- **Storage:** `secret-access.kql` expands each batch into `SecretAccess`, one row per vault operation, kept 90 days
  like `AuditEvents`. Each row holds:
  - the vault, operation and result;
  - the object's type and name;
  - the caller's object and app ids;
  - the correlation id.

  It never holds the value.

### 3. The correlation is a function over both

- **`SecretAccessCorrelation(lookback, window)`** returns every secret read with its caller, as one of two kinds:
  - **an agent's own principal:** the row names the agent. This is an ID-02 finding, because agents hold no secrets.
  - **a platform component:** the row lists the agents and trace ids of the calls that used that credential in the
    window after the read. The match is the credential's secret reference on the gateway's audit events.
- **`AgentSecretAccess(agentId, lookback)`** is SC-03's query for one agent: every secret it read itself, and every
  secret used on its calls.
- *Reason:* correlating in the audit store needs no new path through the request, and adds nothing on the request
  path. The two logs already share the secret's name and the time, and the store is where reviewers already look.

## Consequences

- **New items:**
  - `deploy/azure/audit/secret-access.kql` and `keyvault-diagnostics.bicep`;
  - the diagnostics namespace in `main.bicep`;
  - the credential fields on the gateway's audit event.
- **Operations:** apply `keyvault-diagnostics.bicep` to every vault in the credential inventory. The quarterly
  review reads `SecretAccessCorrelation` for unexpected callers and for any `agent` row.
- **Not covered here:**
  - **Reads by other platform services:** only the gateway's injected credentials are tied to calls. Reads of a
    service's own connection strings show the service's identity, which is the right granularity, because they serve
    no single call.
  - **Archive:** `SecretAccess` is kept 90 days hot and is not copied to the write-once archive. Key Vault's own log
    in the platform's Log Analytics workspace is the long-term copy.

## Verification

| Req | Verification |
|---|---|
| SC-03 | `build/check_kql.py` against the Kusto emulator: Key Vault records are expanded (both claim formats; other categories dropped). A gateway read correlates to the agent and trace that used the credential after it, and not to a call before it. An agent's own read is flagged. `AgentSecretAccess` returns the agent's row. `GatewayInjectedForwardingTests.Apply_InjectsCredential_AndNoCallerTokens` checks the audit event's credential fields |
