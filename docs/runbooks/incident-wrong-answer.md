# Incident: Wrong Answer to an External User (TD-03)

**Signal.** A customer, member or partner reports a wrong, harmful or unauthorized answer from an agent. Or an external
persona's call is under review.

**Impact.** Possible harm to the user, regulatory exposure for output that reached an external party, and loss of
trust.

## Diagnose

1. Get the trace id or the time and the agent from the report. Find the calls with `GET /v1/audit/invocations`, then
   follow the `traceId` through the traces. The call span carries the tool, the server, the data classes and the
   decision. Content is not in telemetry.
2. Establish whether the agent used the right tools and data:
   - Were the calls allowed under its contract?
   - Was inspection `passed`?
   - Which server versions answered?
3. Check the risk record: the agent's tier, and the `outputImpact` and `channel` axes of its latest assessment
   (`GET /v1/agents/{id}/risk-assessments`).

## Act

1. **Contain.** If the agent keeps answering wrongly, suspend it (`POST /v1/agents/{id}/transitions` to `Suspended`).
   For urgency, deny it at the gateway as well ([ep01-deny.md](ep01-deny.md)).
2. **Correct the record with the user,** through the owning business process. The sponsor leads.
3. **Re-assess.** If output reaches external parties more than the assessment assumed, propose a new five-axis
   assessment. The re-tier rules then apply to its next contract.
4. **Fix the cause:** a tool returning wrong data (the server owner), a prompt or model issue (the agent team), or a
   missing control (an inspection policy row for its tier).

## Verify

- The corrected behaviour is confirmed against a replay in a non-production environment.
- The sponsor recertifies the agent before it is reactivated.

## Escalate

The sponsor owns the user outcome. Compliance decides whether it is reportable.
