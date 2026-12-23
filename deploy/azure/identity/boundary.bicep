// The agent identity boundary (ADR-0024, ID-03, HI-03): one resource group per environment that alone may hold agent
// identities, the policies that refuse an agent identity anywhere else or not from an approved template, and the one
// principal per environment (that environment's provisioning service connection) allowed to write there. Deploy it as a deployment stack with deny
// settings (deploy-boundary.sh), so even a subscription owner cannot hand-craft an identity in the boundary.

targetScope = 'subscription'

var contract = loadJsonContent('identity-contract.json')
var boundaryPolicy = loadJsonContent('policies/agent-identity-boundary.json')
var templatePolicy = loadJsonContent('policies/agent-identity-template.json')
var federationPolicy = loadJsonContent('policies/agent-identity-federation.json')

@description('Environments, each with the OIDC issuers its agent identities may federate with (its cluster; the approved low-code platform) and the object id of its own provisioning service connection, the only principal that writes its agent identities.')
@minLength(1)
param environments array

@description('Azure region of the resource groups.')
param location string

var boundaryGroups = [for e in environments: '${contract.boundaryResourceGroupPrefix}${e.name}']

resource boundaryDefinition 'Microsoft.Authorization/policyDefinitions@2023-04-01' = {
  name: 'gg-agent-identity-boundary'
  properties: {
    policyType: 'Custom'
    mode: boundaryPolicy.mode
    displayName: boundaryPolicy.displayName
    description: boundaryPolicy.description
    parameters: boundaryPolicy.parameters
    policyRule: boundaryPolicy.policyRule
  }
}

resource templateDefinition 'Microsoft.Authorization/policyDefinitions@2023-04-01' = {
  name: 'gg-agent-identity-template'
  properties: {
    policyType: 'Custom'
    mode: templatePolicy.mode
    displayName: templatePolicy.displayName
    description: templatePolicy.description
    parameters: templatePolicy.parameters
    policyRule: templatePolicy.policyRule
  }
}

resource federationDefinition 'Microsoft.Authorization/policyDefinitions@2023-04-01' = {
  name: 'gg-agent-identity-federation'
  properties: {
    policyType: 'Custom'
    mode: federationPolicy.mode
    displayName: federationPolicy.displayName
    description: federationPolicy.description
    parameters: federationPolicy.parameters
    policyRule: federationPolicy.policyRule
  }
}

resource boundaryAssignment 'Microsoft.Authorization/policyAssignments@2024-04-01' = {
  name: 'gg-agent-identity-boundary'
  properties: {
    displayName: boundaryPolicy.displayName
    policyDefinitionId: boundaryDefinition.id
    enforcementMode: 'Default'
    parameters: { boundaryResourceGroups: { value: boundaryGroups } }
  }
}

resource groups 'Microsoft.Resources/resourceGroups@2024-03-01' = [for (e, i) in environments: {
  name: boundaryGroups[i]
  location: location
  tags: { '${contract.tags.environment}': e.name }
}]

module perEnvironment 'modules/boundary-group.bicep' = [for (e, i) in environments: {
  name: 'agent-identity-boundary-${e.name}'
  scope: groups[i]
  params: {
    environment: e.name
    allowedIssuers: e.issuers
    provisionerPrincipalId: e.provisionerPrincipalId
    templateDefinitionId: templateDefinition.id
    federationDefinitionId: federationDefinition.id
    applicationTemplate: contract.templates.application
    enterpriseTemplate: contract.templates.enterprise
  }
}]

@description('The agent identity resource groups, for the directory reconciliation to enumerate.')
output resourceGroups array = boundaryGroups
