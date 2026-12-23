// GatewayGovernance platform on Azure (docs/deploy/azure.md): the network, AKS, registry, data services, audit store
// and workload identities every platform service needs. Entra app registrations are a separate deployment
// (entra.bicep) because they need directory permissions; scripts/deploy.sh runs both and writes the Helm values.
//
// Every data service is private-endpoint only and Entra-authenticated: no connection string in this deployment holds
// a password or key. The only Key Vault secrets are keys the services generate material with (scripts/bootstrap-secrets.sh).

targetScope = 'resourceGroup'

@description('Azure region.')
param location string = resourceGroup().location

@description('Short prefix for resource names (lowercase letters and digits).')
@minLength(3)
@maxLength(10)
param namePrefix string

@description('Operator addresses (CIDR) allowed to the Key Vault and a public API server for bootstrap. Empty keeps both private.')
param operatorIpRanges array = []

@description('Object id of the operator who bootstraps secrets (Key Vault Secrets and Certificates Officer). Empty skips.')
param operatorPrincipalId string = ''

@description('Operator principal type.')
@allowed(['User', 'Group', 'ServicePrincipal'])
param operatorPrincipalType string = 'User'

@description('Entra groups with Kubernetes cluster admin.')
param clusterAdminGroupObjectIds array = []

@description('Private AKS API server. A public one is limited to operatorIpRanges.')
param privateCluster bool = true

@description('AKS control plane tier.')
@allowed(['Free', 'Standard'])
param aksTier string = 'Standard'

@description('AKS node size.')
param aksVmSize string = 'Standard_D4ds_v5'

@description('AKS minimum nodes.')
param aksMinNodes int = 3

@description('AKS maximum nodes.')
param aksMaxNodes int = 9

@description('Encrypt node disks at host (register Microsoft.Compute/EncryptionAtHost first; deploy.sh does).')
param encryptionAtHost bool = true

@description('PostgreSQL compute SKU.')
param postgresSku string = 'Standard_D4ds_v5'

@description('PostgreSQL SKU tier.')
@allowed(['Burstable', 'GeneralPurpose', 'MemoryOptimized'])
param postgresTier string = 'GeneralPurpose'

@description('PostgreSQL zone-redundant HA.')
param postgresZoneRedundant bool = true

@description('PostgreSQL geo-redundant backups.')
param postgresGeoBackup bool = true

@description('Optional Entra group that administers PostgreSQL: { objectId, name }. Empty object skips.')
param postgresAdminGroup object = {}

@description('Azure Managed Redis SKU.')
param redisSku string = 'Balanced_B5'

@description('Service Bus Premium messaging units.')
param serviceBusCapacity int = 1

@description('Region for Azure OpenAI (model availability differs by region).')
param openAiLocation string = location

@description('Azure OpenAI model deployments: { name, model, version, sku, capacity }.')
param openAiDeployments array = [
  { name: 'chat', model: 'gpt-4.1-mini', version: '2025-04-14', sku: 'Standard', capacity: 50 }
]

@description('Hosts the cluster may reach beyond the platform defaults (e.g. api.anthropic.com for a vendor binding).')
param extraAllowedFqdns array = []

@description('Firewall SKU.')
@allowed(['Standard', 'Premium'])
param firewallSku string = 'Standard'

@description('GitHub repository (owner/name) whose main-branch CI pushes images. Empty creates no CI identity.')
param githubRepository string = 'gatewaygovernance/gatewaygovernance'

@description('Let CI push over the registry\'s public endpoint (GitHub-hosted runners). Off keeps it private.')
param acrPublicPush bool = false

@description('Effective audit retention in years (strictest active compliance profile).')
@minValue(1)
param auditRetentionYears int = 6

@description('ADX SKU for the audit store.')
param adxSku string = 'Standard_E2ads_v5'

@description('Monthly cost budget for this resource group, in the billing currency. 0 creates none.')
@minValue(0)
param monthlyBudget int = 0

@description('Addresses the budget alerts go to. deploy.sh uses the signed-in operator\'s address when this is empty.')
param budgetContactEmails array = []

@description('Budget start: the first day of the deployment month.')
param budgetStartDate string = utcNow('yyyy-MM-01')

// Workload identities, one per service account. Namespaces match the chart's network policies.
var workloads = [
  { key: 'mcpGateway', name: 'mcp-gateway', namespace: 'mcp-gateway', serviceAccount: 'mcp-gateway' }
  { key: 'llmGateway', name: 'llm-gateway', namespace: 'llm-gateway', serviceAccount: 'llm-gateway' }
  { key: 'registry', name: 'registry', namespace: 'mcp-registry', serviceAccount: 'registry' }
  { key: 'observability', name: 'observability', namespace: 'mcp-observability', serviceAccount: 'observability' }
  { key: 'controlPlaneUi', name: 'control-plane-ui', namespace: 'mcp-observability', serviceAccount: 'control-plane-ui' }
  { key: 'guardrail', name: 'guardrail', namespace: 'mcp-guardrail', serviceAccount: 'guardrail' }
  { key: 'otelCollector', name: 'otel-collector', namespace: 'otel-collector', serviceAccount: 'otel-collector' }
  { key: 'dbBootstrap', name: 'db-bootstrap', namespace: 'platform-bootstrap', serviceAccount: 'db-bootstrap' }
  { key: 'stackHealth', name: 'stack-health', namespace: 'stack-health', serviceAccount: 'stack-health' }
  { key: 'configApplier', name: 'config-applier', namespace: 'platform-bootstrap', serviceAccount: 'config-applier' }
]

// Topics (Platform.Messaging IntegrationTopics) and their subscribers; siem is the SIEM connector's subscription.
var topics = [
  { name: 'contract-changed', subscriptions: ['mcp-gateway'] }
  { name: 'catalog-changed', subscriptions: ['mcp-gateway'] }
  { name: 'agent-state-changed', subscriptions: ['mcp-gateway'] }
  { name: 'enforcement-changed', subscriptions: ['registry'] }
  { name: 'tool-manifest-mismatch', subscriptions: ['registry'] }
  { name: 'agent-lifecycle', subscriptions: ['observability', 'siem'] }
  { name: 'sponsor-alerts', subscriptions: ['siem'] }
  { name: 'reconciliation-drift', subscriptions: ['siem'] }
]

var suffix = uniqueString(resourceGroup().id)
var compactPrefix = toLower(replace(namePrefix, '-', ''))

module budget 'modules/budget.bicep' = if (monthlyBudget > 0 && !empty(budgetContactEmails)) {
  name: 'budget'
  params: {
    name: '${namePrefix}-monthly'
    amount: monthlyBudget
    contactEmails: budgetContactEmails
    startDate: budgetStartDate
  }
}

module monitoring 'modules/monitoring.bicep' = {
  name: 'monitoring'
  params: { location: location, namePrefix: namePrefix }
}

module network 'modules/network.bicep' = {
  name: 'network'
  params: {
    location: location
    namePrefix: namePrefix
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsWorkspaceId
    extraAllowedFqdns: extraAllowedFqdns
    firewallSku: firewallSku
  }
}

module dns 'modules/private-dns.bicep' = {
  name: 'private-dns'
  params: { location: location, vnetId: network.outputs.vnetId }
}

module identities 'modules/workload-identities.bicep' = {
  name: 'workload-identities'
  params: { location: location, namePrefix: namePrefix, workloads: workloads }
}

resource ciIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = if (!empty(githubRepository)) {
  name: '${namePrefix}-ci-id'
  location: location
}

var id = toObject(identities.outputs.identities, w => w.key)

module aks 'modules/aks.bicep' = {
  name: 'aks'
  params: {
    location: location
    name: '${namePrefix}-aks'
    tier: aksTier
    privateCluster: privateCluster
    authorizedIpRanges: operatorIpRanges
    subnetId: network.outputs.aksSubnetId
    vmSize: aksVmSize
    minNodes: aksMinNodes
    maxNodes: aksMaxNodes
    encryptionAtHost: encryptionAtHost
    adminGroupObjectIds: clusterAdminGroupObjectIds
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsWorkspaceId
    monitorWorkspaceId: monitoring.outputs.monitorWorkspaceId
  }
}

module federation 'modules/federation.bicep' = {
  name: 'federation'
  dependsOn: [identities]
  params: {
    namePrefix: namePrefix
    workloads: workloads
    issuer: aks.outputs.oidcIssuer
    ciIdentityName: empty(githubRepository) ? '' : ciIdentity.name
    githubRepository: githubRepository
  }
}

module acr 'modules/acr.bicep' = {
  name: 'acr'
  params: {
    location: location
    name: '${compactPrefix}acr${suffix}'
    publicPush: acrPublicPush
    // The kubelet pulls workloads; the stack health scanner reads the images it scans.
    pullPrincipalIds: [aks.outputs.kubeletPrincipalId, id.stackHealth.principalId]
    pushPrincipalIds: empty(githubRepository) ? [] : [ciIdentity!.properties.principalId]
  }
}

module vault 'modules/keyvault.bicep' = {
  name: 'keyvault'
  params: {
    location: location
    name: take('${compactPrefix}kv${suffix}', 24)
    operatorIpRanges: operatorIpRanges
    operatorPrincipalId: operatorPrincipalId
    operatorPrincipalType: operatorPrincipalType
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsWorkspaceId
  }
}

module postgres 'modules/postgres.bicep' = {
  name: 'postgres'
  params: {
    location: location
    name: '${namePrefix}-pg-${suffix}'
    skuName: postgresSku
    skuTier: postgresTier
    zoneRedundant: postgresZoneRedundant
    geoRedundantBackup: postgresGeoBackup
    administrators: concat(
      [ { objectId: id.dbBootstrap.principalId, name: id.dbBootstrap.name, type: 'ServicePrincipal' } ],
      empty(postgresAdminGroup) ? [] : [ { objectId: postgresAdminGroup.objectId, name: postgresAdminGroup.name, type: 'Group' } ]
    )
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsWorkspaceId
  }
}

module redis 'modules/redis.bicep' = {
  name: 'redis'
  params: {
    location: location
    name: '${namePrefix}-redis-${suffix}'
    skuName: redisSku
    users: [
      { name: id.mcpGateway.name, objectId: id.mcpGateway.principalId }
      { name: id.llmGateway.name, objectId: id.llmGateway.principalId }
      { name: id.observability.name, objectId: id.observability.principalId }
      { name: id.controlPlaneUi.name, objectId: id.controlPlaneUi.principalId }
    ]
  }
}

module serviceBus 'modules/servicebus.bicep' = {
  name: 'servicebus'
  params: {
    location: location
    name: '${namePrefix}-sb-${suffix}'
    capacity: serviceBusCapacity
    topics: topics
    senderPrincipalIds: [id.registry.principalId, id.mcpGateway.principalId, id.llmGateway.principalId, id.observability.principalId]
    receivers: [
      { principalId: id.mcpGateway.principalId, topic: 'contract-changed' }
      { principalId: id.mcpGateway.principalId, topic: 'catalog-changed' }
      { principalId: id.mcpGateway.principalId, topic: 'agent-state-changed' }
      { principalId: id.registry.principalId, topic: 'enforcement-changed' }
      { principalId: id.registry.principalId, topic: 'tool-manifest-mismatch' }
      { principalId: id.observability.principalId, topic: 'agent-lifecycle' }
    ]
  }
}

module openAi 'modules/openai.bicep' = {
  name: 'openai'
  params: {
    location: openAiLocation
    name: '${namePrefix}-aoai-${suffix}'
    deployments: openAiDeployments
    userPrincipalIds: [id.llmGateway.principalId]
  }
}

module audit '../audit/main.bicep' = {
  name: 'audit'
  params: {
    location: location
    // The audit store's storage, Event Hubs and Data Explorer names are global, so they carry the suffix too.
    namePrefix: take('${compactPrefix}${suffix}', 12)
    retentionYears: auditRetentionYears
    adxSku: adxSku
    senderPrincipalIds: [id.mcpGateway.principalId, id.llmGateway.principalId, id.registry.principalId, id.observability.principalId]
    viewerPrincipalIds: [id.registry.clientId]
  }
}

module vaultAudit '../audit/keyvault-diagnostics.bicep' = {
  name: 'keyvault-audit'
  params: {
    vaultName: vault.outputs.name
    authorizationRuleId: audit.outputs.diagnosticsAuthorizationRuleId
    hubName: audit.outputs.diagnosticsHubName
  }
}

var zones = dns.outputs.zoneIds

var endpoints = [
  { name: 'acr', resourceId: acr.outputs.id, groupId: 'registry', zones: [zones.acr] }
  { name: 'kv', resourceId: vault.outputs.id, groupId: 'vault', zones: [zones.keyVault] }
  { name: 'pg', resourceId: postgres.outputs.id, groupId: 'postgresqlServer', zones: [zones.postgres] }
  { name: 'redis', resourceId: redis.outputs.id, groupId: 'redisEnterprise', zones: [zones.redis] }
  { name: 'sb', resourceId: serviceBus.outputs.id, groupId: 'namespace', zones: [zones.serviceBus] }
  { name: 'aoai', resourceId: openAi.outputs.id, groupId: 'account', zones: [zones.openAi] }
  { name: 'audit-eh', resourceId: audit.outputs.eventHubsNamespaceId, groupId: 'namespace', zones: [zones.serviceBus] }
  { name: 'audit-adx', resourceId: audit.outputs.adxClusterId, groupId: 'cluster', zones: [zones.kusto, zones.blob, zones.queue, zones.table] }
]

module privateEndpoints 'modules/private-endpoints.bicep' = {
  name: 'private-endpoints'
  params: {
    location: location
    namePrefix: namePrefix
    subnetId: network.outputs.privateEndpointSubnetId
    endpoints: endpoints
  }
}

@description('Workload identities by key (name, id, principalId, clientId), for entra.bicep and the Helm values.')
output workloadIdentities object = id
output tenantId string = tenant().tenantId
output aksName string = aks.outputs.name
output oidcIssuer string = aks.outputs.oidcIssuer
output acrLoginServer string = acr.outputs.loginServer
output ciClientId string = empty(githubRepository) ? '' : ciIdentity!.properties.clientId
output keyVaultName string = vault.outputs.name
output postgresHost string = postgres.outputs.host
output redisEndpoint string = '${redis.outputs.host}:${redis.outputs.port}'
output serviceBusNamespace string = serviceBus.outputs.fullyQualifiedNamespace
output auditEventHubsNamespace string = audit.outputs.eventHubsNamespace
output auditEventHubName string = audit.outputs.eventHubName
output adxClusterUri string = audit.outputs.adxClusterUri
output openAiEndpoint string = openAi.outputs.endpoint
output egressProxy string = network.outputs.egressProxy
output egressProxyAddress string = network.outputs.firewallPrivateIp
