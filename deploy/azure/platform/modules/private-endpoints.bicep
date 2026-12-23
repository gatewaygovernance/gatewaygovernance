// The platform's private endpoints: { name, resourceId, groupId, zones } each, in the endpoint subnet.

@description('Azure region.')
param location string

@description('Short prefix for resource names.')
param namePrefix string

@description('Private endpoint subnet id.')
param subnetId string

@description('Endpoints: { name, resourceId, groupId, zones }.')
param endpoints array

module endpoint 'private-endpoint.bicep' = [for e in endpoints: {
  name: 'pe-${e.name}'
  params: {
    location: location
    name: '${namePrefix}-${e.name}-pe'
    resourceId: e.resourceId
    groupId: e.groupId
    subnetId: subnetId
    zoneIds: e.zones
  }
}]
