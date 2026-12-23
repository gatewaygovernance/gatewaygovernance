# Contributing

Thank you for helping. GatewayGovernance is security infrastructure, so contributions follow a few firm rules.

## Ground rules

- **Security first.** When you face a design choice, take the secure option and say why in the pull request. Do not
  weaken a control to make a test pass. Make the control switchable through the controls file instead
  ([ADR-0011](../adr/0011-control-configuration.md)), with `enforce` as the default.
- **Report vulnerabilities privately.** Never in a public issue. See [`SECURITY.md`](https://github.com/gatewaygovernance/gatewaygovernance/blob/main/SECURITY.md).
- **No secrets, ever.** Not in code, configuration, tests or fixtures. CI scans the whole history with gitleaks.
  Workloads authenticate with workload identity.
- **Decisions are recorded.** A change to architecture, a trust boundary, or a public contract needs an ADR in
  `docs/adr`. Number it next in sequence, and use the same structure as the existing ones.

## Code

- **Build:** C# on .NET 10. Warnings are errors, and every public type and member needs an XML doc comment.
- **Keep files small and focused.** Prefer one concept per file. Share code through the `Platform.*` libraries
  instead of copying it.
- **Tests:** every change carries tests. Integration tests run the real service in process, against real PostgreSQL
  and Redis containers. A fix includes a regression test that fails without it.
- **APIs:** an HTTP API change regenerates its OpenAPI description (`UPDATE_OPENAPI=1 dotnet test --filter
  "FullyQualifiedName~PublishedDescription"`). Commit the description with the change.
- **Dependencies:** add a package only with a reason. Pin it in `Directory.Packages.props`. The supply-chain gate fails
  on vulnerable or disallowed-license packages. Third-party images and charts are pinned in `deploy/versions.env`.

## Pull requests

- **Commits:** use [Conventional Commits](https://www.conventionalcommits.org): `feat(scope):`, `fix(scope):`,
  `docs:`, `chore:`, and so on. Say why, not only what.
- **CI must pass:** build and tests, supply chain (vulnerabilities, licenses, SBOMs, secrets), deployment checks
  (Helm, kubeconform, Bicep, KQL, alert rules, shellcheck, identity policies), and the documentation build.
- **One concern per pull request.** Describe what it changes, how it was tested, and any control or behaviour change
  an operator will notice.
- **License:** the project uses the GatewayGovernance Source-Available License 1.0. Contributions need the
  [Contributor License Agreement](https://github.com/gatewaygovernance/gatewaygovernance/blob/main/CLA.md), accepted by
  ticking its box in the pull request. You keep your copyright.
