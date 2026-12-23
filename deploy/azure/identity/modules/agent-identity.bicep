// One agent identity in one environment (ADR-0024, ID-03): a user-assigned managed identity in that environment's
// agent identity resource group, tagged with class, sponsor, registry id, environment and template, federated only with
// the given issuer and subjects. Used only by application-agent.bicep and enterprise-agent.bicep; the boundary policies
// refuse an identity whose tags do not match one of those templates.

targetScope = 'resourceGroup'

var contract = loadJsonContent('../identity-contract.json')

@description('Agent class, set by the template, never by the caller (agent-class).')
@allowed([ 'application', 'enterprise' ])
param agentClass string

@description('Agent key in the registry (lower case, digits and hyphens).')
@minLength(3)
@maxLength(40)
param agentKey string

@description('Registry id of the agent.')
param registryId string

@description('Registry id of the sponsor.')
param sponsorId string

@description('Environment this identity belongs to; it must be the resource group\'s environment.')
@minLength(2)
@maxLength(12)
param environment string

@description('OIDC issuer the identity federates with (the environment\'s cluster or the approved low-code platform).')
param issuer string

@description('Federated subjects (for a cluster: system:serviceaccount:<namespace>:<service account>).')
@minLength(1)
param subjects array

@description('Azure region.')
param location string = resourceGroup().location

var name = '${contract.namePrefix}${agentKey}-${environment}'

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: name
  location: location
  tags: {
    '${contract.tags.class}': agentClass
    '${contract.tags.sponsor}': sponsorId
    '${contract.tags.registryId}': registryId
    '${contract.tags.environment}': environment
    '${contract.tags.template}': contract.templates[agentClass]
  }
}

@batchSize(1)
resource federation 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = [for (subject, index) in subjects: {
  parent: identity
  name: 'federation-${index}'
  properties: {
    issuer: issuer
    subject: subject
    audiences: [ contract.audience ]
  }
}]

@description('Object id of the identity, registered in the registry for this environment.')
output principalId string = identity.properties.principalId

@description('Client id of the identity, set as the workload identity client id.')
output clientId string = identity.properties.clientId

@description('Resource id of the identity.')
output resourceId string = identity.id
