// Audit pipeline infrastructure (plan item 4.9, call-audit, registry-audit-retention):
//   gateways/registry --(managed identity)--> Event Hubs --(data connection)--> ADX AuditEvents (90 days hot)
//   --(continuous export)--> Blob container with a time-based immutability (WORM) policy = effective retention.
// Retention comes from the active compliance profiles (strictest wins); a unit test keeps main.parameters.json in sync.
// Locking the immutability policy is irreversible, so it is a separate, approved pipeline step (lock-immutability.sh).

targetScope = 'resourceGroup'

@description('Azure region.')
param location string = resourceGroup().location

@description('Short prefix for resource names.')
@minLength(3)
@maxLength(12)
param namePrefix string

@description('Effective audit retention in years (maximum minimum across active compliance profiles).')
@minValue(1)
param retentionYears int

@description('Object ids of gateway and registry managed identities that send audit events.')
param senderPrincipalIds array

@description('Object ids allowed to query audit (registry managed identity, auditors group).')
param viewerPrincipalIds array

@description('ADX SKU. A Dev(No SLA)_ SKU runs one node with no SLA, for test environments only.')
param adxSku string = 'Standard_E2ads_v5'

var adxDevSku = startsWith(adxSku, 'Dev(No SLA)')

var retentionDays = retentionYears * 366
var hubName = 'mcp-audit'
var diagnosticsHubName = 'keyvault-diagnostics'

resource eventHubs 'Microsoft.EventHub/namespaces@2024-01-01' = {
  name: '${namePrefix}-audit-ehns'
  location: location
  sku: { name: 'Standard', tier: 'Standard', capacity: 2 }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
    publicNetworkAccess: 'Disabled'
    zoneRedundant: true
  }
}

// Public access stays off; trusted services (ADX ingestion with its managed identity) pass, senders use the private
// endpoint the platform deployment adds.
resource auditNetwork 'Microsoft.EventHub/namespaces/networkRuleSets@2024-01-01' = {
  parent: eventHubs
  name: 'default'
  properties: {
    publicNetworkAccess: 'Disabled'
    defaultAction: 'Deny'
    trustedServiceAccessEnabled: true
  }
}

resource hub 'Microsoft.EventHub/namespaces/eventhubs@2024-01-01' = {
  parent: eventHubs
  name: hubName
  properties: {
    partitionCount: 8
    messageRetentionInDays: 7
  }
}

resource adxConsumer 'Microsoft.EventHub/namespaces/eventhubs/consumergroups@2024-01-01' = {
  parent: hub
  name: 'adx'
}

resource siemConsumer 'Microsoft.EventHub/namespaces/eventhubs/consumergroups@2024-01-01' = {
  parent: hub
  name: 'siem'
}

// Key Vault diagnostics (SC-03, ADR-0025). Azure Monitor diagnostic settings send to Event Hubs with an authorization
// rule, so they get a namespace of their own with one send-only rule; the audit namespace keeps local auth off.
resource diagnosticsHubs 'Microsoft.EventHub/namespaces@2024-01-01' = {
  name: '${namePrefix}-diag-ehns'
  location: location
  sku: { name: 'Standard', tier: 'Standard', capacity: 1 }
  properties: {
    minimumTlsVersion: '1.2'
    publicNetworkAccess: 'Disabled'
    zoneRedundant: true
  }
}

// Azure Monitor diagnostic settings and ADX ingestion reach this namespace as trusted services.
resource diagnosticsNetwork 'Microsoft.EventHub/namespaces/networkRuleSets@2024-01-01' = {
  parent: diagnosticsHubs
  name: 'default'
  properties: {
    publicNetworkAccess: 'Disabled'
    defaultAction: 'Deny'
    trustedServiceAccessEnabled: true
  }
}

resource diagnosticsHub 'Microsoft.EventHub/namespaces/eventhubs@2024-01-01' = {
  parent: diagnosticsHubs
  name: diagnosticsHubName
  properties: {
    partitionCount: 2
    messageRetentionInDays: 7
  }
}

resource diagnosticsConsumer 'Microsoft.EventHub/namespaces/eventhubs/consumergroups@2024-01-01' = {
  parent: diagnosticsHub
  name: 'adx'
}

resource diagnosticsSend 'Microsoft.EventHub/namespaces/authorizationRules@2024-01-01' = {
  parent: diagnosticsHubs
  name: 'diagnostics-send'
  properties: { rights: [ 'Send' ] }
}

resource archive 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: toLower(replace('${namePrefix}auditarch', '-', ''))
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_GZRS' }
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    networkAcls: { defaultAction: 'Deny', bypass: 'AzureServices' }
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    publicNetworkAccess: 'Disabled'
    immutableStorageWithVersioning: { enabled: true }
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: archive
  name: 'default'
  properties: {
    isVersioningEnabled: true
    deleteRetentionPolicy: { enabled: true, days: 30 }
    containerDeleteRetentionPolicy: { enabled: true, days: 30 }
  }
}

resource archiveContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'audit-archive'
  properties: {
    publicAccess: 'None'
  }
}

resource worm 'Microsoft.Storage/storageAccounts/blobServices/containers/immutabilityPolicies@2023-05-01' = {
  parent: archiveContainer
  name: 'default'
  properties: {
    immutabilityPeriodSinceCreationInDays: retentionDays
    allowProtectedAppendWrites: true
  }
}

resource adx 'Microsoft.Kusto/clusters@2023-08-15' = {
  name: '${namePrefix}audit'
  location: location
  sku: { name: adxSku, tier: adxDevSku ? 'Basic' : 'Standard', capacity: adxDevSku ? 1 : 2 }
  identity: { type: 'SystemAssigned' }
  properties: {
    enableDiskEncryption: true
    enableDoubleEncryption: true
    enableStreamingIngest: false
    publicNetworkAccess: 'Disabled'
    // Outbound calls (continuous export, external tables, http and sql plugins) reach only the archive account and
    // this deployment's own Event Hubs namespaces, so a query cannot send audit data anywhere else.
    restrictOutboundNetworkAccess: 'Enabled'
    allowedFqdnList: [
      '${archive.name}.blob.${environment().suffixes.storage}'
      split(split(eventHubs.properties.serviceBusEndpoint, '//')[1], ':')[0]
      split(split(diagnosticsHubs.properties.serviceBusEndpoint, '//')[1], ':')[0]
    ]
  }
}

// Continuous export reaches the archive (public access off) through a managed private endpoint. The connection is
// created pending; deploy/azure/platform/scripts/deploy.sh approves it.
resource archiveEndpoint 'Microsoft.Kusto/clusters/managedPrivateEndpoints@2023-08-15' = {
  parent: adx
  name: 'audit-archive'
  properties: {
    privateLinkResourceId: archive.id
    groupId: 'blob'
    requestMessage: 'ADX continuous export to the audit archive'
  }
}

resource database 'Microsoft.Kusto/clusters/databases@2023-08-15' = {
  parent: adx
  name: 'audit'
  location: location
  kind: 'ReadWrite'
  properties: {
    hotCachePeriod: 'P31D'
    softDeletePeriod: 'P90D'
  }
}

resource schema 'Microsoft.Kusto/clusters/databases/scripts@2023-08-15' = {
  parent: database
  name: 'audit-schema'
  properties: {
    scriptContent: replace(loadTextContent('audit-schema.kql'), '{{archiveContainerUri}}', '${archive.properties.primaryEndpoints.blob}audit-archive')
    continueOnErrors: false
  }
}

resource secretAccessSchema 'Microsoft.Kusto/clusters/databases/scripts@2023-08-15' = {
  parent: database
  name: 'secret-access'
  dependsOn: [schema]
  properties: {
    // The script is schema and functions only; it holds no secret.
    #disable-next-line use-secure-value-for-secure-inputs
    scriptContent: loadTextContent('secret-access.kql')
    continueOnErrors: false
  }
}

resource keyVaultIngestion 'Microsoft.Kusto/clusters/databases/dataConnections@2023-08-15' = {
  parent: database
  name: 'keyvault-diagnostics'
  location: location
  kind: 'EventHub'
  dependsOn: [secretAccessSchema]
  properties: {
    eventHubResourceId: diagnosticsHub.id
    consumerGroup: diagnosticsConsumer.name
    tableName: 'KeyVaultDiagnostics'
    mappingRuleName: 'KeyVaultDiagnosticsMapping'
    dataFormat: 'MULTIJSON'
    managedIdentityResourceId: adx.id
  }
}

resource ingestion 'Microsoft.Kusto/clusters/databases/dataConnections@2023-08-15' = {
  parent: database
  name: 'audit-eventhub'
  location: location
  kind: 'EventHub'
  dependsOn: [schema]
  properties: {
    eventHubResourceId: hub.id
    consumerGroup: adxConsumer.name
    tableName: 'AuditEvents'
    mappingRuleName: 'AuditEventMapping'
    dataFormat: 'JSON'
    managedIdentityResourceId: adx.id
  }
}

var eventHubsDataSender = '2b629674-e913-4c01-ae53-ef4638d8f975'
var eventHubsDataReceiver = 'a638d3c7-ab3a-418d-83e6-5f17a39d4fde'
var storageBlobDataContributor = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

resource senders 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in senderPrincipalIds: {
  name: guid(hub.id, principalId, eventHubsDataSender)
  scope: hub
  properties: {
    principalId: principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', eventHubsDataSender)
    principalType: 'ServicePrincipal'
  }
}]

resource adxReceiver 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(hub.id, adx.id, eventHubsDataReceiver)
  scope: hub
  properties: {
    principalId: adx.identity.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', eventHubsDataReceiver)
    principalType: 'ServicePrincipal'
  }
}

resource adxDiagnosticsReceiver 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(diagnosticsHub.id, adx.id, eventHubsDataReceiver)
  scope: diagnosticsHub
  properties: {
    principalId: adx.identity.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', eventHubsDataReceiver)
    principalType: 'ServicePrincipal'
  }
}

resource adxArchiveWriter 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(archive.id, adx.id, storageBlobDataContributor)
  scope: archive
  properties: {
    principalId: adx.identity.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributor)
    principalType: 'ServicePrincipal'
  }
}

resource viewers 'Microsoft.Kusto/clusters/databases/principalAssignments@2023-08-15' = [for (principalId, i) in viewerPrincipalIds: {
  parent: database
  name: 'viewer-${i}'
  properties: {
    principalId: principalId
    principalType: 'App'
    role: 'Viewer'
    tenantId: subscription().tenantId
  }
}]

output eventHubsNamespaceId string = eventHubs.id
output adxClusterId string = adx.id
output adxPrincipalId string = adx.identity.principalId
output eventHubsNamespace string = '${eventHubs.name}.servicebus.windows.net'
output eventHubName string = hubName
output adxClusterUri string = adx.properties.uri
output archiveContainerId string = archiveContainer.id
output retentionDays int = retentionDays
output diagnosticsAuthorizationRuleId string = diagnosticsSend.id
output diagnosticsHubName string = diagnosticsHubName
