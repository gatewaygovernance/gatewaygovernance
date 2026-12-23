# Supply Chain and Licensing (MG-O04, PCI DSS 6.3.2)

Plan item 6.13. Gates run in CI ([.github/workflows/ci.yml](../../.github/workflows/ci.yml)) and locally (`build/supply-chain.sh`).

| Gate | Tool | Fails the build when |
|---|---|---|
| Dependency vulnerabilities | `dotnet list package --vulnerable --include-transitive` (also nightly) | Any known vulnerable package, direct or transitive |
| SBOM | CycloneDX (`dotnet CycloneDX`) per service | Never fails. The SBOM is published as an artifact and attached to the image as a signed attestation. |
| Licenses | `build/check_licenses.py` against `build/license-policy.json` | Any component whose license is unknown, not allowed, or denied (copyleft, source-available, fee-bearing EULAs) |
| Image vulnerabilities | Trivy | Fixable critical or high findings |
| Provenance | cosign keyless signing plus SBOM attestation | Unsigned images are refused by cluster admission policy |

The admission policies are in `deploy/admission/verify-platform-images.yaml` (Kyverno, applied by the cluster
bootstrap). In the platform namespaces, `gatewaygovernance-platform-images-only` admits only digest-pinned images from
the platform registry, and `gatewaygovernance-verify-platform-images` admits those only when this repository's `ci.yml`
workflow on `main` signed them keyless and attached its CycloneDX SBOM attestation. Both cover init and ephemeral
containers. A tag is refused, never resolved to a digest, and an image that cannot be checked is refused too.

## Decisions

- **JsonSchema.Net is pinned to 8.0.5.**
  - From 9.0.0 the package ships under the Open Source Maintenance Fee EULA (`OSMFEULA.txt`). It asks commercial users with revenue of $10,000 or more to pay for the published binaries, although the code remains MIT.
  - 8.0.5 is the last plain-MIT release, has no known vulnerabilities, and has the same API surface the gateway uses.
  - The license policy denies `OSMF`, so an accidental upgrade fails CI.
  - Revisit if procurement decides to fund the maintenance fee, or if a security fix lands only in 9.x. In that case, procure, or build 9.x from source, where the fee does not apply.
- **Microsoft.Graph 6.7.0 and Microsoft.Graph.Core 4.0.1.** The NuGet metadata points to a license *file*, which is MIT on inspection. They are recorded as version-pinned exceptions, so every upgrade is re-checked.
- **Status on 2026-10-03.** 104 components across both services: 0 vulnerable, 0 license failures.

## Licensing structure of the platform itself

The gateway and registry are first-party code. Third-party runtime components:

- **.NET runtime and ASP.NET Core:** MIT.
- **Azure SDKs:** MIT.
- **Npgsql:** PostgreSQL.
- **OpenTelemetry:** Apache-2.0.
- **StackExchange.Redis:** MIT.
- **YamlDotNet:** MIT.
- **IdentityModel:** MIT.
- **JsonSchema.Net 8.0.5:** MIT.

There are no per-seat or usage-based licenses. Operational dependencies (Azure services, Keycloak) are governed by existing enterprise agreements.
