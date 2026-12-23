// Azure OpenAI for the LLM gateway (and the evaluation judge, which calls through it). Entra authentication only:
// the LLM gateway's workload identity holds Cognitive Services OpenAI User; no API key exists. Private endpoint only.

@description('Azure region (must offer the model in the chosen deployment type).')
param location string

@description('Account name; also the custom subdomain.')
param name string

@description('Model deployments: { name, model, version, sku, capacity }. sku Standard keeps processing in the account\'s region.')
param deployments array

@description('Principal ids that call the models.')
param userPrincipalIds array

resource account 'Microsoft.CognitiveServices/accounts@2024-10-01' = {
  name: name
  location: location
  kind: 'OpenAI'
  sku: { name: 'S0' }
  identity: { type: 'SystemAssigned' }
  properties: {
    customSubDomainName: name
    disableLocalAuth: true
    publicNetworkAccess: 'Disabled'
    networkAcls: { defaultAction: 'Deny' }
    restrictOutboundNetworkAccess: true
    allowedFqdnList: []
  }
}

@batchSize(1)
resource models 'Microsoft.CognitiveServices/accounts/deployments@2024-10-01' = [for d in deployments: {
  parent: account
  name: d.name
  sku: { name: d.sku, capacity: d.capacity }
  properties: {
    model: { format: 'OpenAI', name: d.model, version: d.version }
    versionUpgradeOption: 'NoAutoUpgrade'
  }
}]

var openAiUser = '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'

resource users 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in userPrincipalIds: {
  name: guid(account.id, principalId, openAiUser)
  scope: account
  properties: {
    principalId: principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', openAiUser)
    principalType: 'ServicePrincipal'
  }
}]

output id string = account.id
output endpoint string = account.properties.endpoint
