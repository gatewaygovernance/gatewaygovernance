// One private endpoint in the platform's endpoint subnet, registered in its private DNS zones.

@description('Azure region.')
param location string

@description('Endpoint name.')
param name string

@description('Target resource id.')
param resourceId string

@description('Private link group (sub-resource), e.g. vault, registry, postgresqlServer, redisEnterprise, namespace, account, cluster, blob.')
param groupId string

@description('Private endpoint subnet id.')
param subnetId string

@description('Private DNS zone ids the endpoint registers in.')
param zoneIds array

resource endpoint 'Microsoft.Network/privateEndpoints@2024-05-01' = {
  name: name
  location: location
  properties: {
    subnet: { id: subnetId }
    privateLinkServiceConnections: [
      {
        name: name
        properties: {
          privateLinkServiceId: resourceId
          groupIds: [groupId]
        }
      }
    ]
  }
}

resource dns 'Microsoft.Network/privateEndpoints/privateDnsZoneGroups@2024-05-01' = {
  parent: endpoint
  name: 'default'
  properties: {
    privateDnsZoneConfigs: [for (zoneId, i) in zoneIds: {
      name: 'zone-${i}'
      properties: { privateDnsZoneId: zoneId }
    }]
  }
}
