// The enterprise agent identity template (ADR-0024, ID-03, agent-class): created by the low-code path (ID-F03), it
// federates with the approved low-code platform (AR-F10) for the one agent it runs. Deploy it once per environment
// with the provisioning service connection, from the registry's enterprise onboarding.
//
//   az deployment group create -g rg-agent-identities-<env> -f deploy/azure/identity/enterprise-agent.bicep \
//     -p agentKey=<key> registryId=<id> sponsorId=<id> environment=<env> platformIssuer=<issuer> platformSubject=<subject>

targetScope = 'resourceGroup'

@description('Agent key in the registry.')
param agentKey string

@description('Registry id of the agent.')
param registryId string

@description('Registry id of the sponsor (the creating user, ID-F03).')
param sponsorId string

@description('Environment being deployed.')
param environment string

@description('OIDC issuer of the approved low-code platform for this environment.')
param platformIssuer string

@description('The platform\'s subject for this one agent.')
param platformSubject string

@description('Azure region.')
param location string = resourceGroup().location

module identity 'modules/agent-identity.bicep' = {
  name: 'agent-identity-${agentKey}-${environment}'
  params: {
    agentClass: 'enterprise'
    agentKey: agentKey
    registryId: registryId
    sponsorId: sponsorId
    environment: environment
    issuer: platformIssuer
    subjects: [ platformSubject ]
    location: location
  }
}

output principalId string = identity.outputs.principalId
output clientId string = identity.outputs.clientId
output resourceId string = identity.outputs.resourceId
