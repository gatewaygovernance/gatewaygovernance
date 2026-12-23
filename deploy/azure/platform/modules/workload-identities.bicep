// One user-assigned managed identity per workload. federation.bicep binds each to its Kubernetes service account once
// the cluster's OIDC issuer exists; Azure roles and Entra app roles are granted to these identities, never to keys.

@description('Azure region.')
param location string

@description('Short prefix for resource names.')
param namePrefix string

@description('Workloads: { key, name, namespace, serviceAccount }.')
param workloads array

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = [for w in workloads: {
  name: '${namePrefix}-${w.name}-id'
  location: location
}]

@description('Per workload: key, name, id, principalId, clientId.')
output identities array = [for (w, i) in workloads: {
  key: w.key
  name: identities[i].name
  id: identities[i].id
  principalId: identities[i].properties.principalId
  clientId: identities[i].properties.clientId
}]
