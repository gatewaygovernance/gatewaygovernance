// One environment's agent identity resource group (ADR-0024): the template and federation policies for this
// environment, and Managed Identity Contributor for this environment's provisioning service connection only: one
// connection per environment, so a dev pipeline can never write a production identity.

targetScope = 'resourceGroup'

@description('Environment of this resource group.')
param environment string

@description('OIDC issuers this environment\'s agent identities may federate with.')
@minLength(1)
param allowedIssuers array

@description('Object id of this environment\'s provisioning service connection.')
param provisionerPrincipalId string

@description('Id of the template policy definition.')
param templateDefinitionId string

@description('Id of the federation policy definition.')
param federationDefinitionId string

@description('Approved application agent template.')
param applicationTemplate string

@description('Approved enterprise agent template.')
param enterpriseTemplate string

// Managed Identity Contributor (built-in role).
var managedIdentityContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'e40ec5ca-96e0-45a2-b4ff-59039f2c2b59')

resource templateAssignment 'Microsoft.Authorization/policyAssignments@2024-04-01' = {
  name: 'gg-agent-identity-template-${environment}'
  properties: {
    displayName: 'Agent identities come from an approved template (${environment})'
    policyDefinitionId: templateDefinitionId
    enforcementMode: 'Default'
    parameters: {
      environment: { value: environment }
      applicationTemplate: { value: applicationTemplate }
      enterpriseTemplate: { value: enterpriseTemplate }
    }
  }
}

resource federationAssignment 'Microsoft.Authorization/policyAssignments@2024-04-01' = {
  name: 'gg-agent-identity-federation-${environment}'
  properties: {
    displayName: 'Agent identities federate only with approved issuers (${environment})'
    policyDefinitionId: federationDefinitionId
    enforcementMode: 'Default'
    parameters: { allowedIssuers: { value: allowedIssuers } }
  }
}

resource provisioner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, provisionerPrincipalId, managedIdentityContributor)
  properties: {
    roleDefinitionId: managedIdentityContributor
    principalId: provisionerPrincipalId
    principalType: 'ServicePrincipal'
  }
}
