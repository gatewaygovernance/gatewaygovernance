// The application agent identity template (ADR-0024, ID-03, agent-class): built by the engineering pipeline, it runs on the
// environment's cluster under its own service account. Deploy it once per environment, as that environment is deployed,
// with the provisioning service connection; nothing else may write to the agent identity resource groups.
//
//   az deployment group create -g rg-agent-identities-<env> -f deploy/azure/identity/application-agent.bicep \
//     -p agentKey=<key> registryId=<id> sponsorId=<id> environment=<env> clusterIssuer=<oidc issuer> namespace=<ns>

targetScope = 'resourceGroup'

@description('Agent key in the registry.')
param agentKey string

@description('Registry id of the agent.')
param registryId string

@description('Registry id of the sponsor.')
param sponsorId string

@description('Environment being deployed.')
param environment string

@description('OIDC issuer of this environment\'s cluster.')
param clusterIssuer string

@description('Namespace the agent runs in.')
param namespace string

@description('Service account the agent runs as; defaults to the agent key.')
param serviceAccount string = agentKey

@description('Azure region.')
param location string = resourceGroup().location

module identity 'modules/agent-identity.bicep' = {
  name: 'agent-identity-${agentKey}-${environment}'
  params: {
    agentClass: 'application'
    agentKey: agentKey
    registryId: registryId
    sponsorId: sponsorId
    environment: environment
    issuer: clusterIssuer
    subjects: [ 'system:serviceaccount:${namespace}:${serviceAccount}' ]
    location: location
  }
}

output principalId string = identity.outputs.principalId
output clientId string = identity.outputs.clientId
output resourceId string = identity.outputs.resourceId
