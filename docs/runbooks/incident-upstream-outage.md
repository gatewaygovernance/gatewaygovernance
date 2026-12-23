# Incident: Upstream or Model Outage (TD-03)

**Signal.** One of:

- `BackendCircuitOpened`, or a rising `upstream` outcome class on `mcp_gateway.tool.calls`.
- A model provider status page reports an incident.
- `upstream_bound_exceeded` spikes for one server.

**Impact.** Agents' tools or models fail closed. Callers get structured errors, never partial results.

## Diagnose

1. Find the scope: `mcp_gateway.tool.calls` by `server` with `outcome="upstream"`. Is it one server, one model, or
   all of them?
2. Check the reason codes in [error-contract.md](../api/error-contract.md):
   - `backend_unavailable`: down or timing out.
   - `upstream_bound_exceeded`: replies too large or too long.
   - `credential_exchange_failed`: identity provider or token exchange.
3. Check the server owner's runbook, `runbookUrl` in the catalog: `GET /v1/catalog/servers/{key}`.

## Act

1. **Do not loosen controls to restore service.** Bounds, forwarding rules and inspection stay as they are.
2. **For one server:** page its `onCall`. The circuit breaker already sheds load from it.
3. **For credentials:** follow [idp-outage.md](idp-outage.md).
4. **For a model provider (LLM gateway):** see [llm-gateway.md](llm-gateway.md). The gateway fails over only between
   bindings of the same model version, never to a different model.
5. **Tell sponsors.** Affected agents' sponsors are listed by `GET /v1/agents`, and sponsors see their own agents at
   `/v1/me/agents`.

## Verify

- The upstream outcome class returns to baseline.
- The circuit closes.

## Escalate

The server or model owner fixes the dependency. Platform on-call owns gateway health.
