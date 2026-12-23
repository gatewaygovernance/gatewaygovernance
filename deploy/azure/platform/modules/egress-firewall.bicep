// Egress firewall: the only way out of the VNet. Nodes route through it (AKS outboundType userDefinedRouting) and pods
// use its explicit proxy, so every external host is named in an application rule. The chart's network policies allow
// pods only the proxy address (the firewall's private IP) on proxyPort.

@description('Azure region.')
param location string

@description('Short prefix for resource names.')
param namePrefix string

@description('AzureFirewallSubnet resource id.')
param subnetId string

@description('Log Analytics workspace for firewall logs.')
param logAnalyticsWorkspaceId string

@description('Additional FQDNs to allow.')
param extraAllowedFqdns array

@description('Firewall SKU tier.')
param sku string

@description('Explicit proxy port for HTTP and CONNECT (the chart\'s network policies allow 3128).')
param proxyPort int = 3128

// Hosts every deployment needs: Entra ID and Microsoft Graph (token validation, the registry's directory reads),
// Azure Resource Manager (reconciliation through Resource Graph), Azure Monitor ingestion (managed Prometheus,
// Defender), Sigstore (Kyverno's keyless image signature checks), and the Trivy vulnerability database on GitHub's
// registry (the stack health scanner).
func host(url string) string => split(url, '/')[2]

var platformFqdns = [
  host(environment().authentication.loginEndpoint)
  host(environment().graph)
  host(environment().resourceManager)
  '*.ingest.monitor.azure.com'
  '*.handler.control.monitor.azure.com'
  'global.handler.control.monitor.azure.com'
  '*.ods.opinsights.azure.com'
  '*.oms.opinsights.azure.com'
  'rekor.sigstore.dev'
  'tuf-repo-cdn.sigstore.dev'
  'ghcr.io'
  'pkg-containers.githubusercontent.com'
]

resource publicIp 'Microsoft.Network/publicIPAddresses@2024-05-01' = {
  name: '${namePrefix}-fw-pip'
  location: location
  sku: { name: 'Standard', tier: 'Regional' }
  zones: ['1', '2', '3']
  properties: {
    publicIPAllocationMethod: 'Static'
    publicIPAddressVersion: 'IPv4'
  }
}

resource policy 'Microsoft.Network/firewallPolicies@2024-05-01' = {
  name: '${namePrefix}-fw-policy'
  location: location
  properties: {
    sku: { tier: sku }
    threatIntelMode: 'Deny'
    explicitProxy: {
      enableExplicitProxy: true
      httpPort: proxyPort
      httpsPort: proxyPort + 1
      enablePacFile: false
    }
  }
}

resource rules 'Microsoft.Network/firewallPolicies/ruleCollectionGroups@2024-05-01' = {
  parent: policy
  name: 'platform'
  properties: {
    priority: 200
    ruleCollections: [
      {
        ruleCollectionType: 'FirewallPolicyFilterRuleCollection'
        name: 'aks-network'
        priority: 100
        action: { type: 'Allow' }
        rules: [
          {
            ruleType: 'NetworkRule'
            name: 'api-server'
            ipProtocols: ['TCP']
            sourceAddresses: ['*']
            destinationAddresses: ['AzureCloud.${location}']
            destinationPorts: ['443']
          }
          {
            ruleType: 'NetworkRule'
            name: 'ntp'
            ipProtocols: ['UDP']
            sourceAddresses: ['*']
            destinationAddresses: ['*']
            destinationPorts: ['123']
          }
        ]
      }
      {
        ruleCollectionType: 'FirewallPolicyFilterRuleCollection'
        name: 'egress-allowlist'
        priority: 200
        action: { type: 'Allow' }
        rules: [
          {
            ruleType: 'ApplicationRule'
            name: 'aks'
            sourceAddresses: ['*']
            fqdnTags: ['AzureKubernetesService']
            protocols: [ { protocolType: 'Https', port: 443 }, { protocolType: 'Http', port: 80 } ]
          }
          {
            ruleType: 'ApplicationRule'
            name: 'platform'
            sourceAddresses: ['*']
            targetFqdns: concat(platformFqdns, extraAllowedFqdns)
            protocols: [ { protocolType: 'Https', port: 443 } ]
          }
        ]
      }
    ]
  }
}

resource firewall 'Microsoft.Network/azureFirewalls@2024-05-01' = {
  name: '${namePrefix}-fw'
  location: location
  zones: ['1', '2', '3']
  dependsOn: [rules]
  properties: {
    sku: { name: 'AZFW_VNet', tier: sku }
    firewallPolicy: { id: policy.id }
    ipConfigurations: [
      {
        name: 'egress'
        properties: {
          subnet: { id: subnetId }
          publicIPAddress: { id: publicIp.id }
        }
      }
    ]
  }
}

resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'log-analytics'
  scope: firewall
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logAnalyticsDestinationType: 'Dedicated'
    logs: [ { categoryGroup: 'allLogs', enabled: true } ]
  }
}

output privateIp string = firewall.properties.ipConfigurations[0].properties.privateIPAddress
output proxyPort int = proxyPort
output publicIp string = publicIp.properties.ipAddress
