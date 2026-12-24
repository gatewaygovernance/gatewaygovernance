# Deploying on AWS

The reference deployment is Azure. On AWS, the platform runs on EKS with equivalent managed services. Identity
stays with Microsoft Entra, federated from the EKS cluster's OIDC issuer, or moves to another OIDC provider. This
page maps each Azure dependency to its AWS counterpart. It also says what works today and what still needs work.

**Status:** not yet deployed on AWS. There is no Terraform or CloudFormation in the repository yet. The settings below
use code paths the test suite covers; the gaps are listed at the end.

## Service mapping

| Azure (reference) | AWS | Setting | Works today |
|---|---|---|---|
| AKS | EKS (managed node groups across 3 AZs) | | Yes: the charts are plain Kubernetes |
| Azure Firewall explicit proxy | An egress proxy (Squid on EC2, or a commercial one) and VPC egress control; or Network Firewall with domain lists | `HTTPS_PROXY`; the charts' proxy CIDR | Yes |
| ACR + Kyverno keyless verification | ECR + Kyverno (the policies' registry host and credentials provider change) | `verify-platform-images.yaml` | Yes |
| PostgreSQL Flexible Server, Entra auth | RDS for PostgreSQL | Connection strings **with** a password (from Secrets Manager) | Yes. Passwordless needs RDS IAM authentication (see gaps) |
| Azure Managed Redis, Entra auth | ElastiCache for Redis (TLS, AUTH token) | `rediss://` connection string with password | Yes |
| Service Bus | Redis Streams (the `Redis` messaging provider) | `Messaging__Provider: Redis` | Yes. SNS and SQS are a gap |
| Event Hubs → Data Explorer → immutable storage | Kinesis Data Firehose → S3 with Object Lock (compliance mode); Athena or OpenSearch for queries | Audit `Transport: Http` to a collector that writes to Firehose, or `Redis` | Partly: there is no native Kinesis transport, and the registry's audited queries need the PostgreSQL query store |
| Key Vault + CSI driver | Secrets Manager + the Secrets Store CSI driver's AWS provider | `keyVault.objects` becomes a `SecretProviderClass` for AWS | Chart change needed (see gaps) |
| Azure OpenAI | Amazon Bedrock (Anthropic or other models through an OpenAI-compatible proxy), or a vendor API | `providers.yaml` binding with a mounted key | Yes, through a vendor binding with a key |
| Entra workload identity | Entra workload identity federated from the EKS OIDC issuer: install the [Azure workload identity webhook](https://azure.github.io/azure-workload-identity/) on EKS | Unchanged | Yes: Entra trusts any OIDC issuer |
| Log Analytics / managed Prometheus | CloudWatch, Amazon Managed Prometheus | | Yes |

## Recommended shape for a first AWS test

1. **EKS** in a VPC with private subnets, no NAT for pods, and egress through the proxy.
2. **Entra** as the identity provider. Run `entra.bicep` unchanged; federate each workload identity with the EKS
   issuer (`az identity federated-credential create --issuer <EKS OIDC URL> --subject system:serviceaccount:<ns>:<sa>`).
3. **Data:** RDS PostgreSQL and ElastiCache. Keep their connection strings (with credentials) in Secrets Manager,
   and rotate them with Secrets Manager rotation.
4. **Messaging and audit:**
   - `Messaging__Provider: Redis`.
   - The audit sink on `Http`, to a small collector that forwards to Kinesis Firehose → S3 with Object Lock in
     compliance mode. Set the Object Lock retention to the strictest active compliance profile.
   - The registry's `AuditPipeline__QueryStore: Postgres`.
5. **Images:** have CI push to ECR. Kyverno verifies the same keyless signatures. In the policies, change the
   registry host, and set `credentials.providers` to `[amazon]`.

## Gaps before AWS is a supported target

| Gap | Work |
|---|---|
| Infrastructure as code | A Terraform module set mirroring `deploy/azure/platform` (VPC, EKS, RDS, ElastiCache, ECR, Secrets Manager, Firehose, S3 Object Lock) |
| Passwordless data plane | RDS IAM authentication in `Platform.Connections.PostgresDataSources` (an AWS token provider next to the Entra one) |
| Native audit transport | A Kinesis transport in `Platform.Audit` (today: `Http` through a forwarder) |
| Messaging | An SNS and SQS transport in `Platform.Messaging` for multi-region fan-out (today: Redis Streams) |
| Secrets in the chart | A `secretStore.provider` value in `platform-service` that renders the AWS provider's `SecretProviderClass` |
| Audited queries | An Athena query store for the registry's audited audit queries (today: PostgreSQL) |
