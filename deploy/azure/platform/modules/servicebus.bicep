// Service Bus for integration events (registry changes, enforcement, alerts). Premium: private endpoints and network
// isolation need it. Entra authentication only (local SAS auth off). Each subscriber gets its own subscription per
// topic; Platform.Messaging names it after the service (Messaging__SubscriptionName).

@description('Azure region.')
param location string

@description('Namespace name (globally unique).')
param name string

@description('Messaging units.')
param capacity int = 1

@description('Topics and their subscriptions: { name, subscriptions: [ names ] }.')
param topics array

@description('Principal ids that publish (Azure Service Bus Data Sender on the namespace).')
param senderPrincipalIds array

@description('Receivers: { principalId, topic } (Azure Service Bus Data Receiver on that topic).')
param receivers array

resource namespace 'Microsoft.ServiceBus/namespaces@2024-01-01' = {
  name: name
  location: location
  sku: { name: 'Premium', tier: 'Premium', capacity: capacity }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
    publicNetworkAccess: 'Disabled'
    zoneRedundant: true
  }
}

resource topicResources 'Microsoft.ServiceBus/namespaces/topics@2024-01-01' = [for topic in topics: {
  parent: namespace
  name: topic.name
  properties: {
    defaultMessageTimeToLive: 'P14D'
    requiresDuplicateDetection: true
    duplicateDetectionHistoryTimeWindow: 'PT10M'
  }
}]

var subscriptions = flatten(map(topics, t => map(t.subscriptions, s => { topic: t.name, name: s })))

resource subscriptionResources 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2024-01-01' = [for s in subscriptions: {
  name: '${namespace.name}/${s.topic}/${s.name}'
  dependsOn: [topicResources]
  properties: {
    maxDeliveryCount: 10
    deadLetteringOnMessageExpiration: true
    lockDuration: 'PT1M'
  }
}]

var dataSender = '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'
var dataReceiver = '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0'

resource senders 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in senderPrincipalIds: {
  name: guid(namespace.id, principalId, dataSender)
  scope: namespace
  properties: {
    principalId: principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', dataSender)
    principalType: 'ServicePrincipal'
  }
}]

resource topicScopes 'Microsoft.ServiceBus/namespaces/topics@2024-01-01' existing = [for r in receivers: {
  parent: namespace
  name: r.topic
}]

resource receiverRoles 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (r, i) in receivers: {
  name: guid(namespace.id, r.topic, r.principalId, dataReceiver)
  scope: topicScopes[i]
  dependsOn: [topicResources]
  properties: {
    principalId: r.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', dataReceiver)
    principalType: 'ServicePrincipal'
  }
}]

output id string = namespace.id
output fullyQualifiedNamespace string = '${namespace.name}.servicebus.windows.net'
