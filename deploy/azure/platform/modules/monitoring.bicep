// Monitoring: a Log Analytics workspace for Azure resource logs (AKS control plane audit, firewall, Key Vault, NSGs)
// and an Azure Monitor workspace for the services' Prometheus metrics (managed Prometheus scrapes the cluster).
// Platform traces and audit go to the observability control plane and the audit store, not here.

@description('Azure region.')
param location string

@description('Short prefix for resource names.')
param namePrefix string

@description('Log Analytics retention in days.')
@minValue(30)
param retentionDays int = 90

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-logs'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: retentionDays
    features: { disableLocalAuth: true }
  }
}

resource metrics 'Microsoft.Monitor/accounts@2023-04-03' = {
  name: '${namePrefix}-metrics'
  location: location
  properties: {}
}

output logAnalyticsWorkspaceId string = logs.id
output monitorWorkspaceId string = metrics.id
