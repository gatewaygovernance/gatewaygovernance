// PostgreSQL Flexible Server for the registry, the observability control plane and LLM budgets. Microsoft Entra
// authentication only (no passwords): each service connects as its workload identity, and the database bootstrap job
// (scripts/bootstrap-databases.sh) creates those roles as the server's Entra administrator. Private endpoint only.

@description('Azure region.')
param location string

@description('Server name (globally unique).')
param name string

@description('PostgreSQL major version.')
param version string = '17'

@description('Compute SKU, e.g. Standard_B2s (Burstable) for a test, Standard_D4ds_v5 (GeneralPurpose) for production.')
param skuName string = 'Standard_D4ds_v5'

@description('SKU tier matching skuName.')
@allowed(['Burstable', 'GeneralPurpose', 'MemoryOptimized'])
param skuTier string = 'GeneralPurpose'

@description('Storage size in GB.')
param storageSizeGB int = 128

@description('Zone-redundant high availability (a standby in another zone). Not available on Burstable.')
param zoneRedundant bool = true

@description('Backup retention in days.')
@minValue(7)
@maxValue(35)
param backupRetentionDays int = 35

@description('Geo-redundant backups.')
param geoRedundantBackup bool = true

@description('Databases to create.')
param databases array = ['registry', 'observability', 'llm_budgets']

@description('Entra administrators: { objectId, name, type } with type ServicePrincipal, Group or User.')
param administrators array

@description('Log Analytics workspace for server logs.')
param logAnalyticsWorkspaceId string

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: name
  location: location
  sku: { name: skuName, tier: skuTier }
  properties: {
    version: version
    storage: { storageSizeGB: storageSizeGB, autoGrow: 'Enabled' }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: tenant().tenantId
    }
    backup: {
      backupRetentionDays: backupRetentionDays
      geoRedundantBackup: geoRedundantBackup ? 'Enabled' : 'Disabled'
    }
    highAvailability: { mode: zoneRedundant ? 'ZoneRedundant' : 'Disabled' }
    network: { publicNetworkAccess: 'Disabled' }
  }
}

// Administrators are added one at a time: the server accepts one administrator change at a time.
@batchSize(1)
resource admins 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = [for admin in administrators: {
  parent: server
  name: admin.objectId
  properties: {
    principalName: admin.name
    principalType: admin.type
    tenantId: tenant().tenantId
  }
}]

// Connection logging for the audit trail; TLS 1.2 is the minimum and require_secure_transport stays on (defaults).
var parameters = {
  log_connections: 'on'
  log_disconnections: 'on'
  ssl_min_protocol_version: 'TLSv1.2'
}

@batchSize(1)
resource settings 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2024-08-01' = [for setting in items(parameters): {
  parent: server
  name: setting.key
  dependsOn: [admins]
  properties: { value: setting.value, source: 'user-override' }
}]

@batchSize(1)
resource dbs 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = [for db in databases: {
  parent: server
  name: db
  dependsOn: [settings]
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}]

resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'log-analytics'
  scope: server
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logs: [ { categoryGroup: 'allLogs', enabled: true } ]
  }
}

output id string = server.id
output host string = server.properties.fullyQualifiedDomainName
