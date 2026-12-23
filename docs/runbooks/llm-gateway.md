# LLM Gateway: Provider Outage, Budget Exhaustion and Model-Traffic Detections (TD-03, ADR-0017)

**Signal.** One of:

- A rising `upstream` outcome class on `llm_gateway.requests`, or `upstream_unavailable`, `upstream_timeout` and
  `upstream_error` refusals.
- `budget_exhausted` refusals, `budget_80` or `budget_100` sponsor alerts, or DET-011 (spend velocity).
- `budget_unavailable` (the budget store is unreachable) or `policy_unavailable`.
- DET-007 (refused virtual key reused), DET-008 (model denial spike), DET-009 (injection above baseline), DET-010
  (regulated data in model traffic) or DET-012 (a provider answered with a new model identity, or a high fallback
  rate on `llm_gateway.fallbacks`).

**Impact.** The gateway fails closed. Agents get the provider-compatible error body with the reason in
`error.code`, never a partial or unchecked answer. A streamed answer that is cut ends with an error event.

## Diagnose

1. **Find the scope** in `llm_gateway.requests` by `model` and `outcome`, and in audit (`EventType == "llm.request"`)
   by `Model`, `ProviderBinding` and `Reason`. Is it one binding, one model, or every model?
2. **Provider outage:** `ProviderBinding` shows which binding served each call. A binding that keeps failing logs
   "trying the next binding" with its status. Bindings are listed on the admin plane:
   `GET https://llm-gateway-admin.<env>:8081/admin/v1/bindings` (MFA administrator).
3. **Budget:** `BudgetUtilization` on the agent's events, and the usage ledger (`<schema>.usage_ledger`) for what
   was charged per call. The agent's budgets are in its contract (`EffectivePolicyDto.Budgets`).
4. **Detections:** open the events by `TraceId`. Audit carries counts by finding (`InspectionViolations`, e.g.
   `llm.prompt:prompt-injection/...`), never prompt or completion text. A refused key appears as its `CredentialId`
   fingerprint, never the key.

## Act

1. **Do not loosen controls to restore service.** Routing, inspection, budgets and ceilings stay as they are; a
   lowering needs a controls-file exception approved in the registry.
2. **Provider outage:** failover already tries the other bindings of the same model version. To add capacity, add a
   binding of the *same* model and version in another region (`providers.yaml`, reviewed, rolled out). Never point
   agents at a different model to work around an outage: it has its own allowlist entry, data classes and evaluation
   (resolved question 9).
3. **Budget exhausted:** the agent waits for the window to reset (`Retry-After`), or its sponsor requests a contract
   change in the registry. Budgets are never raised in the gateway.
4. **Budget store unavailable:** restore PostgreSQL ([../operations/disaster-recovery.md](../operations/disaster-recovery.md)).
   Counters and the ledger are in the gateway's schema (`Budgets:Schema`).
5. **DET-007:** revoke the key in the registry (`POST /v1/agents/{id}/identities/{env}/credentials/{credentialId}/revocation`)
   and issue a new one; with `Credentials: file`, remove its hash from the key file. Follow
   [incident-compromised-identity.md](incident-compromised-identity.md).
6. **DET-009 or DET-010:** follow [incident-regulated-data.md](incident-regulated-data.md). Deny the agent if needed
   ([ep01-deny.md](ep01-deny.md)); the enforcement store is shared with the MCP gateway.
7. **DET-012:** the provider changed the model behind a pinned version. Find the affected outputs by
   `ProviderBinding` and `UpstreamModel` in the audit store. Ask the model owner whether the change was announced;
   if it was not, disable the binding in `providers.yaml` until the model is re-approved. Fallback without a model
   change means the primary binding is failing: follow the upstream steps above.

## Verify

- The upstream outcome class and the refusal reasons return to baseline.
- The budget-store and policy refusals stop.
- New events for the agent show `Decision == "allow"`.

## Escalate

The model owner fixes the provider dependency. The sponsor owns the agent's budgets and contract. Platform on-call
owns gateway health; the detection owner (`Registry.DetectionOwner`) owns DET-007 to DET-012.
