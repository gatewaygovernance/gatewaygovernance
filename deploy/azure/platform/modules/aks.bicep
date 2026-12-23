// AKS for every platform service. Entra-only access (local accounts off, Azure RBAC for Kubernetes), workload identity
// and the OIDC issuer, the Key Vault Secrets Store CSI driver, Cilium network policy (the chart's default-deny
// policies), zone-spread nodes, egress only through the firewall, and the control-plane audit log to Log Analytics.

@description('Azure region.')
param location string

@description('Cluster name.')
param name string

@description('Kubernetes version; empty takes the region default.')
param kubernetesVersion string = ''

@description('Free or Standard (uptime SLA) control plane.')
@allowed(['Free', 'Standard'])
param tier string = 'Standard'

@description('Private API server (reach it through the VNet or az aks command invoke).')
param privateCluster bool = true

@description('Addresses allowed to reach a public API server (CIDR). Ignored for a private cluster; required otherwise.')
param authorizedIpRanges array = []

@description('Node subnet id.')
param subnetId string

@description('Node size.')
param vmSize string = 'Standard_D4ds_v5'

@description('Minimum node count (spread across zones).')
@minValue(1)
param minNodes int = 3

@description('Maximum node count.')
param maxNodes int = 9

@description('Encrypt node temp disks and caches at host (needs the EncryptionAtHost feature registered on the subscription).')
param encryptionAtHost bool = true

@description('Entra group ids with cluster admin (Azure Kubernetes Service RBAC Cluster Admin).')
param adminGroupObjectIds array = []

@description('Log Analytics workspace for the control-plane audit log.')
param logAnalyticsWorkspaceId string

@description('Azure Monitor workspace for managed Prometheus.')
param monitorWorkspaceId string

resource controlPlane 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${name}-control-plane-id'
  location: location
}

// The control plane manages the node subnet's load balancer and reads the route table.
var networkContributor = '4d97b98b-1d4f-4787-a291-c67834d212e7'
var vnetId = substring(subnetId, 0, indexOf(subnetId, '/subnets/'))

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' existing = {
  name: last(split(vnetId, '/'))
}

resource controlPlaneNetwork 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vnetId, controlPlane.id, networkContributor)
  scope: vnet
  properties: {
    principalId: controlPlane.properties.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', networkContributor)
    principalType: 'ServicePrincipal'
  }
}

resource cluster 'Microsoft.ContainerService/managedClusters@2024-09-01' = {
  name: name
  location: location
  sku: { name: 'Base', tier: tier }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${controlPlane.id}': {} }
  }
  dependsOn: [controlPlaneNetwork]
  properties: {
    kubernetesVersion: empty(kubernetesVersion) ? null : kubernetesVersion
    dnsPrefix: name
    enableRBAC: true
    disableLocalAccounts: true
    aadProfile: {
      managed: true
      enableAzureRBAC: true
      tenantID: tenant().tenantId
      adminGroupObjectIDs: adminGroupObjectIds
    }
    oidcIssuerProfile: { enabled: true }
    securityProfile: {
      workloadIdentity: { enabled: true }
      imageCleaner: { enabled: true, intervalHours: 24 }
    }
    autoUpgradeProfile: {
      upgradeChannel: 'patch'
      nodeOSUpgradeChannel: 'NodeImage'
    }
    apiServerAccessProfile: privateCluster ? {
      enablePrivateCluster: true
      privateDNSZone: 'system'
      enablePrivateClusterPublicFQDN: false
    } : {
      enablePrivateCluster: false
      authorizedIPRanges: authorizedIpRanges
    }
    networkProfile: {
      networkPlugin: 'azure'
      networkPluginMode: 'overlay'
      networkDataplane: 'cilium'
      networkPolicy: 'cilium'
      podCidr: '192.168.0.0/16'
      serviceCidr: '10.21.0.0/16'
      dnsServiceIP: '10.21.0.10'
      outboundType: 'userDefinedRouting'
      loadBalancerSku: 'standard'
    }
    agentPoolProfiles: [
      {
        name: 'system'
        mode: 'System'
        type: 'VirtualMachineScaleSets'
        osType: 'Linux'
        osSKU: 'AzureLinux'
        vmSize: vmSize
        osDiskType: 'Ephemeral'
        osDiskSizeGB: 128
        availabilityZones: ['1', '2', '3']
        enableAutoScaling: true
        count: minNodes
        minCount: minNodes
        maxCount: maxNodes
        maxPods: 110
        vnetSubnetID: subnetId
        enableEncryptionAtHost: encryptionAtHost
        upgradeSettings: { maxSurge: '33%' }
      }
    ]
    addonProfiles: {
      azureKeyvaultSecretsProvider: {
        enabled: true
        config: { enableSecretRotation: 'true', rotationPollInterval: '2m' }
      }
      azurepolicy: { enabled: true }
    }
    azureMonitorProfile: {
      metrics: { enabled: true }
    }
  }
}

resource auditLog 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'log-analytics'
  scope: cluster
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logAnalyticsDestinationType: 'Dedicated'
    logs: [
      { category: 'kube-audit-admin', enabled: true }
      { category: 'guard', enabled: true }
      { category: 'kube-apiserver', enabled: true }
    ]
  }
}

// Managed Prometheus: the cluster's metrics agent sends to the Azure Monitor workspace through this rule.
resource collectionEndpoint 'Microsoft.Insights/dataCollectionEndpoints@2023-03-11' = {
  name: 'MSProm-${location}-${name}'
  location: location
  kind: 'Linux'
  properties: {}
}

resource collectionRule 'Microsoft.Insights/dataCollectionRules@2023-03-11' = {
  name: 'MSProm-${location}-${name}'
  location: location
  kind: 'Linux'
  properties: {
    dataCollectionEndpointId: collectionEndpoint.id
    dataSources: {
      prometheusForwarder: [
        { name: 'PrometheusDataSource', streams: ['Microsoft-PrometheusMetrics'], labelIncludeFilter: {} }
      ]
    }
    destinations: {
      monitoringAccounts: [ { name: 'MonitoringAccount1', accountResourceId: monitorWorkspaceId } ]
    }
    dataFlows: [ { streams: ['Microsoft-PrometheusMetrics'], destinations: ['MonitoringAccount1'] } ]
  }
}

resource collectionAssociation 'Microsoft.Insights/dataCollectionRuleAssociations@2023-03-11' = {
  name: 'MSProm-${location}-${name}'
  scope: cluster
  properties: { dataCollectionRuleId: collectionRule.id }
}

output id string = cluster.id
output name string = cluster.name
output oidcIssuer string = cluster.properties.oidcIssuerProfile.issuerURL
output kubeletPrincipalId string = cluster.properties.identityProfile.kubeletidentity.objectId
output secretsProviderClientId string = cluster.properties.addonProfiles.azureKeyvaultSecretsProvider.identity.clientId
