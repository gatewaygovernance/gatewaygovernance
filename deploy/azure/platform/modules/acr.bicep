// Container registry for the platform's signed images (Kyverno verifies them at admission). Entra authentication only;
// reachable through its private endpoint. CI pushes with its GitHub OIDC identity (AcrPush); the cluster pulls with
// its kubelet identity (AcrPull).

@description('Azure region.')
param location string

@description('Registry name (globally unique, alphanumeric).')
param name string

@description('Allow pushes over the public endpoint (GitHub-hosted runners). Authentication is still required; off keeps the registry private-endpoint only.')
param publicPush bool = false

@description('Principal ids that pull images.')
param pullPrincipalIds array

@description('Principal ids that push images (CI).')
param pushPrincipalIds array

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: name
  location: location
  sku: { name: 'Premium' }
  properties: {
    adminUserEnabled: false
    anonymousPullEnabled: false
    dataEndpointEnabled: true
    publicNetworkAccess: publicPush ? 'Enabled' : 'Disabled'
    networkRuleBypassOptions: 'AzureServices'
    zoneRedundancy: 'Enabled'
    policies: {
      retentionPolicy: { status: 'enabled', days: 30 }
      exportPolicy: { status: publicPush ? 'enabled' : 'disabled' }
    }
  }
}

var acrPull = '7f951dda-4ed3-4680-a7ca-43fe172d538d'
var acrPush = '8311e382-0749-4cb8-b61a-304f252e45ec'

resource pullers 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in pullPrincipalIds: {
  name: guid(registry.id, principalId, acrPull)
  scope: registry
  properties: {
    principalId: principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPull)
    principalType: 'ServicePrincipal'
  }
}]

resource pushers 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in pushPrincipalIds: {
  name: guid(registry.id, principalId, acrPush)
  scope: registry
  properties: {
    principalId: principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPush)
    principalType: 'ServicePrincipal'
  }
}]

output id string = registry.id
output loginServer string = registry.properties.loginServer
