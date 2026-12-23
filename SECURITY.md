# Security policy

GatewayGovernance is security infrastructure, so we treat vulnerability reports as our top priority.

## Reporting a vulnerability

**Do not open a public issue, pull request or discussion.** Report privately through GitHub's
[private vulnerability reporting](https://github.com/gatewaygovernance/gatewaygovernance/security/advisories/new).

Please include:

- the affected component and version (commit);
- what an attacker can do, and the preconditions;
- steps to reproduce, or a proof of concept;
- any suggested fix.

| Step | Target time |
|---|---|
| Acknowledgement | 3 business days |
| First assessment | 10 business days |
| Fix for critical or high severity | 30 days |

We coordinate disclosure with you, and credit you in the advisory unless you prefer not to be named.

## Supported versions

Security fixes go to the `main` branch and the latest release. Deployments should track the latest release.

## Scope

**In scope:** the code in this repository; its container images, charts and infrastructure templates; and the
default configuration they ship with.

**Out of scope:** findings that need an already-compromised cluster administrator or identity provider;
denial-of-service through resource exhaustion without amplification; and issues in third-party dependencies that
are already fixed upstream. For those, say which pinned version needs a bump. See `deploy/versions.env` and the
[stack health](docs/operations/stack-health.md) scan.

## Hardening references

- [Security audit, November 2026](docs/security/audit-2026-11.md)
- [Penetration test scope](docs/security/pentest-scope.md)
- [Supply chain](docs/operations/supply-chain.md)
- [Credential inventory](docs/operations/credential-inventory.md)
