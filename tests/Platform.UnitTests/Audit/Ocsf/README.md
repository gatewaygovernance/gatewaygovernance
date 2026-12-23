# OCSF 1.9.0 class schemas

JSON Schemas of the four OCSF classes the SIEM sink writes (ADR-0028), exported from the OCSF schema server with the
profiles the mapper uses. `OcsfEventTests` validates every mapped event type against them. OCSF is licensed under
Apache-2.0.

To re-export, for example after a move to a later OCSF version:

```bash
for c in api_activity authentication detection_finding entity_management; do
  curl -s "https://schema.ocsf.io/schema/1.9.0/classes/$c?profiles=security_control,ai_operation,trace" -o "$c.schema.json"
done
```
