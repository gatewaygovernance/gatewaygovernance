// Azure Managed Redis for shared gateway state (sessions, rate limits, enforcement), alert de-duplication and the
// control-plane UI key ring. TLS only, Entra authentication only (access keys off), private endpoint only. No eviction:
// enforcement and rate-limit state must not disappear under memory pressure.

@description('Azure region.')
param location string

@description('Cache name (globally unique).')
param name string

@description('SKU, e.g. Balanced_B1 for a test, Balanced_B5 or larger for production.')
param skuName string = 'Balanced_B5'

@description('Workload identities that use the cache: { name, objectId }.')
param users array

resource cache 'Microsoft.Cache/redisEnterprise@2025-07-01' = {
  name: name
  location: location
  sku: { name: skuName }
  properties: {
    minimumTlsVersion: '1.2'
    highAvailability: 'Enabled'
    publicNetworkAccess: 'Disabled'
  }
}

resource database 'Microsoft.Cache/redisEnterprise/databases@2025-07-01' = {
  parent: cache
  name: 'default'
  properties: {
    clientProtocol: 'Encrypted'
    port: 10000
    clusteringPolicy: 'EnterpriseCluster'
    evictionPolicy: 'NoEviction'
    accessKeysAuthentication: 'Disabled'
  }
}

@batchSize(1)
resource access 'Microsoft.Cache/redisEnterprise/databases/accessPolicyAssignments@2025-07-01' = [for user in users: {
  parent: database
  name: replace(user.name, '-', '')
  properties: {
    accessPolicyName: 'default'
    user: { objectId: user.objectId }
  }
}]

output id string = cache.id
output host string = cache.properties.hostName
output port int = 10000
