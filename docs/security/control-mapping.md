# Control mapping to NIST SP 800-53

**Status:** Approved and implemented. [ADR-0029](../adr/0029-control-keys.md) records the decision.

GatewayGovernance has 28 switchable controls. Each has a descriptive key (`write-approval`), which controls files,
profiles, policy and audit events use, and references to the NIST SP 800-53 Rev. 5 controls it relates to
(`AC-3(2)`). This page lists every key with its former ID, its NIST references and the reason for each match. A test
checks that the tables match the code.

NIST IDs are references and not keys, because several controls in one component share the same NIST control.

## Sources

| Source | Version used | Role |
|---|---|---|
| [NIST SP 800-53 Rev. 5, OSCAL catalog](https://github.com/usnistgov/oscal-content/tree/main/nist.gov/SP800-53/rev5/json) | Release 5.2.0 | Primary set |
| [OWASP Top 10 for LLM Applications](https://genai.owasp.org/top-10-for-llm-applications-2026/) | 2026 | Threat reference |
| [OWASP Top 10 for Agentic Applications](https://genai.owasp.org/top-10-for-agentic-applications-2026/) | 2026, released 2025-12-09 | Threat reference |
| [MITRE ATLAS](https://github.com/mitre-atlas/atlas-data) | 2026.12 | Threat and mitigation reference |

The OWASP LLM list was renumbered in 2026, so always cite the year. For example, Excessive Agency was `LLM06:2025` and
is now `LLM03:2026`. OWASP's older `/llm-top-10/` page still shows the 2025 list.

### Is a newer AI-specific set a better fit?

Not yet, for either one.

- **NIST AI overlays (formerly COSAiS).** NIST renamed the project
  [COSIS](https://csrc.nist.gov/projects/cosis) on 2026-10-20. Two initial public drafts came out on 2026-12-11, with
  comments due 2027-02-12: [IR 8605](https://csrc.nist.gov/pubs/ir/8605/ipd) (overview and methodology) and
  [IR 8605A](https://csrc.nist.gov/pubs/ir/8605/a/ipd) (predictive systems). The volumes for generative and agentic
  systems, which are the ones that fit this project, are planned for 2027. The overlays select and tailor SP 800-53
  controls, so mapping to SP 800-53 now is the right preparation for them.
- **OWASP agentic list.** It fits our threats better than any other list, but it names risks, not controls. Ten risks
  cannot identify 28 controls. Use it as a reference.

## Mapping

**Fit** compares our behaviour with the text of the NIST control:

- **Exact:** the control does what the NIST text says, for the systems it covers.
- **Partial:** it does some of what the text says, or does it at one point only.
- **Broad:** the intent is related, but the text does not describe this behaviour.

Result for the 30 former IDs: 11 exact, 16 partial, 3 broad. A match is not a claim of
compliance. SP 800-53 controls also need policy, procedure and assessment that software alone does not provide.

### Identity and access

| Former ID | Key | Primary NIST control | Fit | Reason | Related |
|---|---|---|---|---|---|
| `EB-02` | `token-scopes` | AC-3 Access Enforcement | Partial | Refuses a token without the scopes its issuer must grant. One input to the access decision, not all of it. | AC-6, IA-13(3) |
| `AS-01` | `persona-assurance` | IA-2 Identification and Authentication (Organizational Users) | Partial | Checks the identity provider and assurance level behind a sign-in. The sign-in itself happens elsewhere. | IA-8, IA-12, IA-13 |
| `PL-10` | `session-limit` | IA-11 Re-authentication | Exact | Requires a new sign-in once the last one is older than the tier allows. | AC-12 |
| `PL-02` | `workload-identity` | IA-9 Service Identification and Authentication | Partial | Requires a stronger form of service authentication at high tiers. Lower tiers may use keys. | IA-5 |
| `SP-07` | `admin-mfa` | IA-2(1) Multi-factor Authentication to Privileged Accounts | Exact | People prove MFA before administrative changes. | IA-2(2) |
| `HI-05` | `token-claim-screening` | AC-4(15) Detection of Unsanctioned Information | Partial | Finds sensitive data in token claims and refuses the token. NIST words this for transfers between security domains. | SI-10 |

### Tool governance

| Former ID | Key | Primary NIST control | Fit | Reason | Related |
|---|---|---|---|---|---|
| `MG-02` | `contract-authorization` | AC-3 Access Enforcement | Exact | Refuses any tool, prompt or resource the contract does not grant. | AC-6 |
| `PL-01` | `manifest-pinning` | SI-7 Software, Firmware, and Information Integrity | Exact | Detects a tool definition that changed since approval, and refuses it. | SI-7(1), CM-3 |
| `PL-09` | `write-approval` | AC-3(2) Dual Authorization | Broad | A person approves each write the agent makes. NIST requires two authorized people. | AC-3 |
| `MG-01` | `backend-mtls` | IA-9 Service Identification and Authentication | Exact | The gateway proves its identity to each server with a client certificate before any call. | SC-8(1) |
| `MS-03` | `tool-metadata` | AC-16 Security and Privacy Attributes | Partial | Each tool must declare writes, scope and data classes. It covers tools, not all information. | SA-4(9) |
| `MG-F08` | `manifest-signature` | CM-14 Signed Components | Partial | Checks the signature on a server's manifest, not on its software. Runs in audit mode by default. | SI-7(15), SR-4(3) |
| `MS-16` | `approved-server-stack` | CM-7(5) Authorized Software — Allow-by-exception | Partial | Allows only listed SDKs, scaffolds and protocol versions. It checks what the server declares, not what runs. | CM-2, SA-22 |

### Model governance

| Former ID | Key | Primary NIST control | Fit | Reason | Related |
|---|---|---|---|---|---|
| `LG-06` | `contract-authorization` | AC-3 Access Enforcement | Exact | Refuses any model that is not on the agent's allowlist. | AC-6 |
| `PL-07` | `data-model-fit` | AC-4 Information Flow Enforcement | Exact | Blocks data from flowing to a model that is not cleared for its class. | AC-4(8), SA-9 |
| `PL-08` | `provider-hosted-features` | CM-7 Least Functionality | Exact | Prohibits provider-side tools and state. | AC-20, SA-9 |
| `PL-06` | `uninspectable-content` | SI-10(5) Restrict Inputs to Trusted Sources and Approved Formats | Exact | Accepts only content types the guardrail can read. | AC-4(8) |
| `LG-04` | `budgets` | SC-6 Resource Availability | Partial | Allocates tokens by quota, as the text says. Limits on spend go beyond it. | SC-5 |
| `PL-03`, `MG-05` | `rate-limits` | SC-5 Denial-of-service Protection | Partial | Limits request floods per agent, tool and model. It does not cover network-level attacks. | SC-5(2), SC-6 |

### Data protection and safety

| Former ID | Key | Primary NIST control | Fit | Reason | Related |
|---|---|---|---|---|---|
| `PL-04` | `prompt-inspection` | SI-10 Information Input Validation | Partial | Checks prompts for injection and sensitive data. NIST is about valid syntax and meaning, not adversarial language. | AC-4(8), SC-7(10) |
| `PL-05` | `completion-inspection` | SI-15 Information Output Filtering | Partial | Filters model answers before release. It looks for prohibited content, not for expected content. | AC-4(8), SC-7(10) |
| `MG-06` | `result-inspection` | SI-15 Information Output Filtering | Partial | Filters tool results for leaks and injection before they reach the agent. | SI-10, AC-4(8) |
| `PL-11` | `content-safety` | SI-15 Information Output Filtering | Broad | Withholds harmful answers. SP 800-53 has no control for harmful content. | None |
| `ID-01` | `nonprod-data` | SA-3(2) Use of Live or Operational Data | Partial | Blocks regulated data outside production. NIST allows it with approval. | SI-12(2), PM-25 |

### Agent governance

| Former ID | Key | Primary NIST control | Fit | Reason | Related |
|---|---|---|---|---|---|
| `ID-04` | `agent-class` | AC-2 Account Management | Broad | Sets an agent's class from how it was created. NIST requires account types, but not this way of assigning them. | AC-16 |
| `ID-06` | `class-limits` | AC-6 Least Privilege | Partial | Caps what a low-code agent may be granted. It applies to one agent class only. | AC-2(11) |
| `LC-04` | `directory-reconciliation` | AC-2(3) Disable Accounts | Exact | Suspends an identity whose directory record contradicts the registry. | CA-7 |
| `MG-08` | `pipeline-only-config` | CM-5 Access Restrictions for Change | Exact | Only the reviewed pipeline may change configuration. | CM-3, CM-5(1) |
| `AR-01` | `approved-agent-stack` | CM-7(5) Authorized Software — Allow-by-exception | Partial | Allows only agents that declare an approved SDK. Runs in audit mode by default. | CM-2, SA-22 |

### Built-in protections cited by profiles

These have no switch. They have a key because compliance profiles cite them and the evidence report lists them.

| Former ID | Key | Primary NIST control | Fit | Reason |
|---|---|---|---|---|
| `MG-04` | `agent-enforcement-levels` | AC-2(3) Disable Accounts | Partial | An operator can throttle or deny one agent. |
| `MG-07` | `call-audit` | AU-12 Audit Record Generation | Exact | Every call produces one audit record. |
| `MG-09` | `credential-protection` | IA-5 Authenticator Management | Partial | Inventories and protects the gateway's own credentials. |
| `MG-10` | `session-binding` | SC-23 Session Authenticity | Exact | A request cannot run under another agent's session. |
| `RG-01` | `identity-attestation` | IA-4 Identifier Management | Partial | Records that someone verified an agent's identity. |
| `RG-03` | `registry-audit-trail` | AU-9 Protection of Audit Information | Exact | The registry's audit trail is append-only and hash-chained. |
| `RG-04` | `registry-audit-retention` | AU-11 Audit Record Retention | Exact | Registry audit records are exported and kept. |

### Threat references

OWASP and ATLAS entries say why a control exists. `T` entries are ATLAS techniques, and `M` entries are mitigations.

| Key | OWASP LLM (2026) | OWASP agentic | ATLAS |
|---|---|---|---|
| `token-scopes` | LLM03 | ASI03 | AML.T0012, AML.M0026 |
| `persona-assurance` | LLM03 | ASI03 | AML.T0012, AML.M0019 |
| `session-limit` | None | ASI03 | AML.T0091 |
| `workload-identity` | None | ASI03 | AML.T0091.000, AML.M0026 |
| `admin-mfa` | None | ASI03 | AML.T0012 |
| `token-claim-screening` | LLM02 | None | None |
| `contract-authorization` | LLM03 | ASI02, ASI03 | AML.T0053, AML.M0028 |
| `manifest-pinning` | LLM04 | ASI04 | AML.T0109, AML.T0110.000 |
| `write-approval` | LLM03 | ASI02, ASI09 | AML.T0101, AML.M0029 |
| `backend-mtls` | None | ASI07 | None |
| `tool-metadata` | LLM03 | ASI02 | AML.M0028 |
| `manifest-signature` | LLM04 | ASI04 | AML.T0010.005, AML.M0013 |
| `approved-server-stack` | LLM04 | ASI04 | AML.T0010.005, AML.M0023 |
| `approved-agent-stack` | LLM04 | ASI04 | AML.T0010.001, AML.M0023 |
| `data-model-fit` | LLM02 | None | AML.M0020 |
| `provider-hosted-features` | LLM02, LLM03 | ASI02 | AML.T0086 |
| `uninspectable-content` | LLM01 | ASI01 | AML.T0129 |
| `budgets` | LLM06 | ASI08 | AML.T0034, AML.M0036 |
| `rate-limits` | LLM06 | ASI08 | AML.T0029, AML.M0004 |
| `prompt-inspection` | LLM01, LLM02 | ASI01 | AML.T0051, AML.M0020 |
| `completion-inspection` | LLM02, LLM10 | None | AML.M0020 |
| `result-inspection` | LLM01, LLM02 | ASI01 | AML.T0051.001, AML.T0110.002, AML.M0033 |
| `content-safety` | None | None | AML.T0048, AML.M0020 |
| `nonprod-data` | LLM02 | None | None |
| `agent-class` | LLM03 | ASI03 | AML.M0037 |
| `class-limits` | LLM03 | ASI03 | AML.M0037 |
| `directory-reconciliation` | None | ASI10 | AML.T0103 |
| `pipeline-only-config` | None | None | AML.T0081 |

Titles used above:

- **OWASP LLM 2026:** LLM01 Prompt Injection, LLM02 Sensitive Information Disclosure, LLM03 Excessive Agency, LLM04
  Supply Chain, LLM06 Unbounded Consumption, LLM10 Improper Output Handling.
- **OWASP agentic:** ASI01 Agent Goal Hijack, ASI02 Tool Misuse and Exploitation, ASI03 Identity and Privilege Abuse,
  ASI04 Agentic Supply Chain Vulnerabilities, ASI07 Insecure Inter-Agent Communication, ASI08 Cascading Failures,
  ASI09 Human-Agent Trust Exploitation, ASI10 Rogue Agents.

## Merged controls

- **`PL-03` and `MG-05` became `rate-limits`.** Both are rate ceilings, one in each gateway. Each component keeps its
  own settings.
- **`LG-06` and `MG-02` became `contract-authorization`.** Both are default deny against what the agent was granted,
  and neither can be switched off.
- **The merges tighten the LLM gateway.** Tier 3 and 4 floors on these controls used to bind only the MCP gateway. They
  now bind the LLM gateway too, so a shadow period or an agent-level `audit` setting cannot relax the model allowlist or
  rate limits of a tier 3 or 4 agent. An override on the model itself still can.

## Controls without a good NIST match

| Control | Gap | Better reference |
|---|---|---|
| `write-approval` | SP 800-53 has two-person approval, but not one person approving an agent's action | ATLAS AML.M0029 Human In-the-Loop for AI Agent Actions |
| `content-safety` | SP 800-53 does not cover harmful content | ATLAS AML.T0048 External Harms, AML.M0020 Generative AI Guardrails |
| `agent-class` | Specific to this project's agent classes | ATLAS AML.M0037 AI Agent Authority Expansion Controls |

Review these three again when NIST publishes its agentic overlay.

## Titles of related controls

AC-3 Access Enforcement; AC-4(8) Security and Privacy Policy Filters; AC-6 Least Privilege; AC-2(11) Usage Conditions;
AC-12 Session Termination; AC-16 Security and Privacy Attributes; AC-20 Use of External Systems; CA-7 Continuous
Monitoring; CM-2 Baseline Configuration; CM-3 Configuration Change Control; CM-5(1) Automated Access Enforcement and
Audit Records; IA-2(2) Multi-factor Authentication to Non-privileged Accounts; IA-5 Authenticator Management; IA-8
Identification and Authentication (Non-organizational Users); IA-12 Identity Proofing; IA-13 Identity Providers and
Authorization Servers; IA-13(3) Token Management; PM-25 Minimization of Personally Identifiable Information Used in
Testing, Training, and Research; SA-4(9) Functions, Ports, Protocols, and Services in Use; SA-9 External System
Services; SA-22 Unsupported System Components; SC-5 Denial-of-service Protection; SC-5(2) Capacity, Bandwidth, and
Redundancy; SC-6 Resource Availability; SC-7(10) Prevent Exfiltration; SC-8(1) Cryptographic Protection; SI-7(1)
Integrity Checks; SI-7(15) Code Authentication; SI-10 Information Input Validation; SI-12(2) Minimize Personally
Identifiable Information in Testing, Training, and Research; SR-4(3) Validate as Genuine and Not Altered.
