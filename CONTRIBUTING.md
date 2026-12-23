# Contributing to GatewayGovernance

Thank you for helping. The full guide is [docs/contributing/README.md](docs/contributing/README.md). The essentials:

- **Report vulnerabilities privately**, as [SECURITY.md](SECURITY.md) describes, never in a public issue.
- **Choose the secure option** when a design choice comes up, and explain it. A control is switched off through the
  controls file, never by weakening code.
- **Never commit secrets.** CI scans the whole history.
- **Write tests with every change.** A fix needs a regression test, and an API change regenerates its OpenAPI
  description.
- **Use [Conventional Commits](https://www.conventionalcommits.org)**, one concern per pull request, and keep CI green.
- **Record architecture or trust-boundary changes** in an ADR under `docs/adr`.

The project is licensed under the [GatewayGovernance Source-Available License 1.0](LICENSE). Contributions need the
[Contributor License Agreement](CLA.md): you keep your copyright, and the project may license your work commercially.
