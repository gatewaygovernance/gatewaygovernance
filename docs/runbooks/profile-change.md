# Compliance Profile Change and Vendor Agreement Expiry

## Changing active profiles or a profile's content

Profiles (`config/compliance-profiles/*.yaml`) are regulation as configuration (ADR-0005). They drive:

- data categories and classes, and personas
- required vendor agreements
- approval rules
- audit retention
- break-glass limits
- inspection detectors and modes

1. Open a PR with the profile change, or the change to `ComplianceProfiles:Active`. The JSON schema and the profile validator run in CI. For example, detector findings must map to data classes the profile defines.
2. **Retention:** if the composed retention grows, first raise `retentionYears` in `deploy/azure/audit/main.parameters.json` and redeploy the archive immutability policy. CI fails (`AuditInfrastructureTests`) when the archive retention is below the composed retention.
3. **Review:** compliance review (privacy and security officers) approves the PR.
4. **Release:** a new registry release ships the profile set. Gateways receive the new detector rules in every agent's policy within the revalidation window.
5. **Check effects:**
   - `GET /v1/compliance` shows the composed rules.
   - Agents whose categories now need additional agreements show up in `GET /v1/reports/completeness`.

## `VendorAgreementsExpiring`

Agents that touch a regulated category need an active agreement of every type the profiles require, for every vendor of their models and connectors. When an agreement lapses, those agents can no longer pass lifecycle guards.

- `GET /v1/reports/expiring-agreements?withinDays=30` lists them.
- Vendor management renews the agreement and records it: `POST /v1/vendors/{id}/agreements`.
- If renewal will not happen in time, the sponsor plans the agent's suspension.
