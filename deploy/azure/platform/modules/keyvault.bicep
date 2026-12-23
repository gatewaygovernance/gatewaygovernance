// Platform Key Vault: RBAC authorization, purge protection, private endpoint only (unless the operator's addresses
// are allowed for bootstrap). Services read only their own secrets: scripts/bootstrap-secrets.sh creates each secret and
// grants Key Vault Secrets User on that secret alone to the workload that mounts it.

@description('Azure region.')
param location string

@description('Vault name (globally unique).')
param name string

@description('Operator addresses allowed through the vault firewall (CIDR). Empty keeps the vault private-endpoint only.')
param operatorIpRanges array = []

@description('Principal that bootstraps secrets and certificates (Key Vault Secrets Officer and Certificates Officer). Empty skips.')
param operatorPrincipalId string = ''

@description('Operator principal type.')
@allowed(['User', 'Group', 'ServicePrincipal'])
param operatorPrincipalType string = 'User'

@description('Log Analytics workspace for the vault\'s audit log.')
param logAnalyticsWorkspaceId string

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: name
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    enablePurgeProtection: true
    publicNetworkAccess: empty(operatorIpRanges) ? 'Disabled' : 'Enabled'
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
      ipRules: [for range in operatorIpRanges: { value: range }]
    }
  }
}

var secretsOfficer = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
var certificatesOfficer = 'a4417e6f-fecd-4de8-b567-7b0420556985'

resource operatorRoles 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for role in (empty(operatorPrincipalId) ? [] : [secretsOfficer, certificatesOfficer]): {
  name: guid(vault.id, operatorPrincipalId, role)
  scope: vault
  properties: {
    principalId: operatorPrincipalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role)
    principalType: operatorPrincipalType
  }
}]

resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'log-analytics'
  scope: vault
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logs: [ { category: 'AuditEvent', enabled: true } ]
  }
}

output id string = vault.id
output name string = vault.name
output uri string = vault.properties.vaultUri
