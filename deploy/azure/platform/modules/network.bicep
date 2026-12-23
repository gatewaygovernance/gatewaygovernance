// Platform network (docs/deploy/azure.md): one VNet, private endpoints for every data service, and all egress through
// Azure Firewall. Address plan matches the chart's network policies: private endpoints in 10.20.8.0/24 and the egress
// proxy (the firewall's explicit proxy) at the firewall's private address in 10.20.9.0/26.

@description('Azure region.')
param location string

@description('Short prefix for resource names.')
param namePrefix string

@description('VNet address space.')
param addressSpace string = '10.20.0.0/16'

@description('AKS node subnet. Pods use the overlay CIDR, so nodes need only one address each.')
param aksSubnetPrefix string = '10.20.0.0/21'

@description('Private endpoint subnet (the chart\'s network policies allow this range).')
param privateEndpointSubnetPrefix string = '10.20.8.0/24'

@description('Azure Firewall subnet (at least /26).')
param firewallSubnetPrefix string = '10.20.9.0/26'

@description('Log Analytics workspace for firewall and NSG diagnostics.')
param logAnalyticsWorkspaceId string

@description('FQDNs the cluster may reach beyond the AKS, Entra and Azure Monitor defaults (e.g. a model vendor API).')
param extraAllowedFqdns array = []

@description('Firewall SKU. Standard is the minimum with FQDN filtering on the explicit proxy; Premium adds TLS inspection and IDPS.')
@allowed(['Standard', 'Premium'])
param firewallSku string = 'Standard'

module firewall 'egress-firewall.bicep' = {
  name: 'egress-firewall'
  params: {
    location: location
    namePrefix: namePrefix
    subnetId: vnet.properties.subnets[2].id
    logAnalyticsWorkspaceId: logAnalyticsWorkspaceId
    extraAllowedFqdns: extraAllowedFqdns
    sku: firewallSku
  }
}

// Nodes send everything through the firewall; AKS's own outbound type is userDefinedRouting.
resource routes 'Microsoft.Network/routeTables@2024-05-01' = {
  name: '${namePrefix}-aks-rt'
  location: location
  properties: {
    disableBgpRoutePropagation: true
  }
}

resource defaultRoute 'Microsoft.Network/routeTables/routes@2024-05-01' = {
  parent: routes
  name: 'egress-firewall'
  properties: {
    addressPrefix: '0.0.0.0/0'
    nextHopType: 'VirtualAppliance'
    nextHopIpAddress: firewall.outputs.privateIp
  }
}

resource aksNsg 'Microsoft.Network/networkSecurityGroups@2024-05-01' = {
  name: '${namePrefix}-aks-nsg'
  location: location
  properties: { securityRules: [] }
}

// Private endpoints accept traffic from inside the VNet only.
resource endpointNsg 'Microsoft.Network/networkSecurityGroups@2024-05-01' = {
  name: '${namePrefix}-pe-nsg'
  location: location
  properties: {
    securityRules: [
      {
        name: 'allow-vnet'
        properties: {
          priority: 100
          direction: 'Inbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: 'VirtualNetwork'
          sourcePortRange: '*'
          destinationAddressPrefix: privateEndpointSubnetPrefix
          destinationPortRanges: ['443', '5432', '5671', '10000']
        }
      }
      {
        name: 'deny-all'
        properties: {
          priority: 4096
          direction: 'Inbound'
          access: 'Deny'
          protocol: '*'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '*'
        }
      }
    ]
  }
}

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: '${namePrefix}-vnet'
  location: location
  properties: {
    addressSpace: { addressPrefixes: [addressSpace] }
    subnets: [
      {
        name: 'aks-nodes'
        properties: {
          addressPrefix: aksSubnetPrefix
          routeTable: { id: routes.id }
          networkSecurityGroup: { id: aksNsg.id }
          defaultOutboundAccess: false
        }
      }
      {
        name: 'private-endpoints'
        properties: {
          addressPrefix: privateEndpointSubnetPrefix
          networkSecurityGroup: { id: endpointNsg.id }
          privateEndpointNetworkPolicies: 'Enabled'
          defaultOutboundAccess: false
        }
      }
      {
        name: 'AzureFirewallSubnet'
        properties: { addressPrefix: firewallSubnetPrefix }
      }
    ]
  }
}

var nsgLogs = {
  workspaceId: logAnalyticsWorkspaceId
  logs: [ { categoryGroup: 'allLogs', enabled: true } ]
}

resource aksNsgDiagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'log-analytics'
  scope: aksNsg
  properties: nsgLogs
}

resource endpointNsgDiagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'log-analytics'
  scope: endpointNsg
  properties: nsgLogs
}

output vnetId string = vnet.id
output aksSubnetId string = '${vnet.id}/subnets/aks-nodes'
output privateEndpointSubnetId string = '${vnet.id}/subnets/private-endpoints'
output egressProxy string = 'http://${firewall.outputs.privateIp}:${firewall.outputs.proxyPort}'
output firewallPrivateIp string = firewall.outputs.privateIp
