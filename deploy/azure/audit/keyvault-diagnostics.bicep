// Sends one Key Vault's access log to the audit store (SC-03, ADR-0025): every vault that holds a platform or
// injected credential gets this diagnostic setting, so each secret read reaches SecretAccess and is correlated to the
// agent and trace. Deploy it in the vault's resource group with main.bicep's diagnostics outputs:
//
//   az deployment group create -g <vault rg> -f deploy/azure/audit/keyvault-diagnostics.bicep \
//     -p vaultName=<vault> authorizationRuleId=<diagnosticsAuthorizationRuleId> hubName=<diagnosticsHubName>

targetScope = 'resourceGroup'

@description('Key Vault name.')
param vaultName string

@description('The diagnostics namespace\'s send-only authorization rule (main.bicep output diagnosticsAuthorizationRuleId).')
param authorizationRuleId string

@description('Diagnostics event hub (main.bicep output diagnosticsHubName).')
param hubName string = 'keyvault-diagnostics'

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: vaultName
}

resource audit 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'audit-store'
  scope: vault
  properties: {
    eventHubAuthorizationRuleId: authorizationRuleId
    eventHubName: hubName
    logs: [ { category: 'AuditEvent', enabled: true } ]
  }
}
