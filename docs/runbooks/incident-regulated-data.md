# Incident: Regulated-Data Event (TD-03)

**Signal.** One of:

- DET-003 or DET-006 fires.
- A `guardrail.decision` with `blocked` or `redacted` appears for regulated data.
- A report that regulated data reached someone who should not have it.

**Impact.** A possible privacy or regulatory breach. Notification clocks may be running, depending on the active
compliance profiles.

## Diagnose

1. Find the calls: `GET /v1/audit/invocations?agentId=...&decision=deny`, together with the `guardrail.decision`
   events for the same `traceId`.
2. Establish what left the gateway:
   - `blocked`: nothing was returned.
   - `redacted`: masked spans were returned.
   - `flagged`: the result was returned in full.

   `observedDataClasses` says which classes were present.
3. Check whether the data was granted: compare the classes with the agent's contract
   (`GET /v1/agents/{id}/contracts`).

## Act

1. **Contain.** For a `flagged` leak, raise inspection for the server or tool.
   - Set the tool `inspectionMode` to `redact` or `block` in its registration.
   - Or add an `Inspection:Policy` row for the agent's tier.
   - If the agent itself is suspect, deny it ([ep01-deny.md](ep01-deny.md)).
2. **Preserve.** The audit events are on write-once storage, so record the event ids and trace ids in the incident.
3. **Assess notification.** The privacy officer decides under the active profiles. The evidence report
   (`GET /v1/reports/compliance-evidence`) lists the regimes in force.
4. **Fix the cause.** Correct the tool's declared data classes, or the contract's grants, through the pipeline.

## Verify

- The same call now ends `blocked` or `redacted`.
- DET-003 shows no new classes for the agent.

## Escalate

The privacy officer owns notification decisions. Security on-call owns containment.
