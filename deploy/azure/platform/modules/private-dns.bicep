// Private DNS zones for every private endpoint the platform creates, linked to the platform VNet. Kusto needs its
// regional zone plus the storage zones its private endpoint registers.

@description('Azure region (for the regional Kusto zone).')
param location string

@description('Platform VNet id.')
param vnetId string

var zoneNames = [
  'privatelink.azurecr.io'
  'privatelink.vaultcore.azure.net'
  'privatelink.postgres.database.azure.com'
  'privatelink.redis.azure.net'
  'privatelink.servicebus.windows.net'
  'privatelink.openai.azure.com'
  'privatelink.${location}.kusto.windows.net'
  'privatelink.blob.${environment().suffixes.storage}'
  'privatelink.queue.${environment().suffixes.storage}'
  'privatelink.table.${environment().suffixes.storage}'
]

resource zones 'Microsoft.Network/privateDnsZones@2024-06-01' = [for name in zoneNames: {
  name: name
  location: 'global'
}]

resource links 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = [for (name, i) in zoneNames: {
  parent: zones[i]
  name: 'platform-vnet'
  location: 'global'
  properties: {
    registrationEnabled: false
    virtualNetwork: { id: vnetId }
  }
}]

@description('Zone ids by purpose, for the private endpoint module.')
output zoneIds object = {
  acr: zones[0].id
  keyVault: zones[1].id
  postgres: zones[2].id
  redis: zones[3].id
  serviceBus: zones[4].id
  openAi: zones[5].id
  kusto: zones[6].id
  blob: zones[7].id
  queue: zones[8].id
  table: zones[9].id
}
