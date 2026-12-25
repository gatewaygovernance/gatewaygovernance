// Entra app registrations for the platform's APIs, their app roles, and the role grants between platform workloads
// (Microsoft Graph Bicep extension). Deployed after main.bicep with its workloadIdentities output; the deployer needs
// Application Administrator (or Application.ReadWrite.All and AppRoleAssignment.ReadWrite.All).
//
// Role names match the services' constants (RegistryRoles, ObservabilityRoles, AdminOptions, LlmAdminOptions,
// GuardrailInspectionHook); audiences match the Helm values and config/idp. Agents get their roles (Mcp.Invoke,
// Registry.Agent) from their own identity templates (deploy/azure/identity), not here.

extension microsoftGraphV1

@description('main.bicep output workloadIdentities: { <key>: { principalId, clientId, ... } }.')
param workloadIdentities object

@description('AKS OIDC issuer (main.bicep output oidcIssuer), for the control-plane UI\'s federated credential.')
param oidcIssuer string

@description('Control-plane UI sign-in redirect URI, e.g. https://control-plane.example.com/signin-oidc.')
param controlPlaneUiRedirectUri string

@description('Name prefix for app registrations (uniqueName and display name).')
param appPrefix string = 'gatewaygovernance'

@description('Optional Entra group granted the administrator roles (Registry.Admin, Gateway.Admin, LlmGateway.Admin, Observability.Operator). Empty skips.')
param platformAdminGroupObjectId string = ''


var user = ['User']
var app = ['Application']
var both = ['User', 'Application']

// api://<audience>: display name and app roles.
var apis = {
  registry: {
    audience: 'mcp-registry'
    displayName: 'Registry'
    roles: [
      { value: 'Registry.Reader', description: 'Read-only access to registry data.', members: both }
      { value: 'Registry.Editor', description: 'Create and edit registrations, assessments and imports.', members: user }
      { value: 'Registry.Approver', description: 'Approve assessments, attest identities and change lifecycle state.', members: user }
      { value: 'Registry.Admin', description: 'Administrative actions: retirement, audit access.', members: user }
      { value: 'Registry.ComplianceReviewer', description: 'Compliance review of access contracts.', members: user }
      { value: 'Registry.SecurityReviewer', description: 'Confirms the data and action axes of risk assessments.', members: user }
      { value: 'Registry.IdentityAdmin', description: 'Suspends, resumes and disables agent identities; confirms revocations.', members: user }
      { value: 'Registry.SponsorAssigner', description: 'Reassigns agent sponsors.', members: user }
      { value: 'Registry.DetectionOwner', description: 'Owns detection content; reads the registry.', members: user }
      { value: 'Registry.Pipeline', description: 'The GitOps pipeline: the only writer of configuration-owned entities.', members: app }
      { value: 'Registry.Gateway', description: 'Gateways reading effective policies and the catalog.', members: app }
      { value: 'Registry.Agent', description: 'Agent workload identities reading their own contract terms.', members: app }
      { value: 'Registry.DirectoryWebhook', description: 'The directory audit-log forwarder.', members: app }
    ]
  }
  mcpGateway: {
    audience: 'mcp-gateway'
    displayName: 'MCP Gateway'
    roles: [
      { value: 'Mcp.Invoke', description: 'Agents calling MCP servers through the gateway.', members: app }
    ]
  }
  mcpGatewayAdmin: {
    audience: 'mcp-gateway-admin'
    displayName: 'MCP Gateway Admin'
    roles: [
      { value: 'Gateway.Admin', description: 'Gateway administrators (enforcement, cache, sessions).', members: user }
      { value: 'Gateway.Reconciler', description: 'The registry\'s reconciliation job: reads enforcement state.', members: app }
    ]
  }
  llmGateway: {
    audience: 'llm-gateway'
    displayName: 'LLM Gateway'
    roles: [
      { value: 'Llm.Invoke', description: 'Agents calling models through the LLM gateway.', members: app }
    ]
  }
  llmGatewayAdmin: {
    audience: 'llm-gateway-admin'
    displayName: 'LLM Gateway Admin'
    roles: [
      { value: 'LlmGateway.Admin', description: 'LLM gateway administrators.', members: user }
    ]
  }
  guardrail: {
    audience: 'mcp-guardrail'
    displayName: 'Guardrail'
    roles: [
      { value: 'Guardrail.Inspect', description: 'Gateways sending content for inspection.', members: app }
    ]
  }
  observability: {
    audience: 'mcp-observability'
    displayName: 'Observability'
    roles: [
      { value: 'Observability.Ingest', description: 'The platform collector sending platform telemetry.', members: app }
      { value: 'Observability.Ingest.Workload', description: 'The platform collector sending workload telemetry.', members: app }
      { value: 'Observability.Reader', description: 'Read traces and signals for agents in scope.', members: user }
      { value: 'Observability.Operator', description: 'Operate the control plane.', members: user }
      { value: 'Observability.ContentReader', description: 'View captured content (audited).', members: user }
      { value: 'Observability.Feedback', description: 'Applications relaying their users\' ratings.', members: app }
      { value: 'Observability.Exporter', description: 'Export traces as evaluation datasets.', members: user }
      { value: 'Observability.Replayer', description: 'Replay traces against candidate deployments.', members: user }
      { value: 'Observability.HealthReporter', description: 'The stack health scanner reporting vulnerability scans.', members: app }
    ]
  }
}

func roleId(api string, value string) string => guid('gatewaygovernance-app-role', api, value)

// The registry exposes one delegated scope, used by the control-plane UI's read-only registry pages on behalf of the
// signed-in user; the user's own registry roles decide what they see.
var registryScopeId = guid('gatewaygovernance-scope', 'registry', 'access')

resource registryApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-registry'
  displayName: 'GatewayGovernance ${apis.registry.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.registry.audience}']
  api: {
    requestedAccessTokenVersion: 2
    oauth2PermissionScopes: [
      {
        id: registryScopeId
        value: 'Registry.Access'
        type: 'User'
        isEnabled: true
        adminConsentDisplayName: 'Read the registry as the signed-in user'
        adminConsentDescription: 'Lets the control-plane UI call the registry as the signed-in user.'
        userConsentDisplayName: 'Read the registry as you'
        userConsentDescription: 'Lets the control-plane UI call the registry as you.'
      }
    ]
  }
  appRoles: [for r in apis.registry.roles: { id: roleId('registry', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

resource mcpGatewayApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-mcp-gateway'
  displayName: 'GatewayGovernance ${apis.mcpGateway.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.mcpGateway.audience}']
  api: { requestedAccessTokenVersion: 2 }
  appRoles: [for r in apis.mcpGateway.roles: { id: roleId('mcpGateway', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

resource mcpGatewayAdminApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-mcp-gateway-admin'
  displayName: 'GatewayGovernance ${apis.mcpGatewayAdmin.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.mcpGatewayAdmin.audience}']
  api: { requestedAccessTokenVersion: 2 }
  appRoles: [for r in apis.mcpGatewayAdmin.roles: { id: roleId('mcpGatewayAdmin', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

resource llmGatewayApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-llm-gateway'
  displayName: 'GatewayGovernance ${apis.llmGateway.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.llmGateway.audience}']
  api: { requestedAccessTokenVersion: 2 }
  appRoles: [for r in apis.llmGateway.roles: { id: roleId('llmGateway', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

resource llmGatewayAdminApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-llm-gateway-admin'
  displayName: 'GatewayGovernance ${apis.llmGatewayAdmin.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.llmGatewayAdmin.audience}']
  api: { requestedAccessTokenVersion: 2 }
  appRoles: [for r in apis.llmGatewayAdmin.roles: { id: roleId('llmGatewayAdmin', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

resource guardrailApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-guardrail'
  displayName: 'GatewayGovernance ${apis.guardrail.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.guardrail.audience}']
  api: { requestedAccessTokenVersion: 2 }
  appRoles: [for r in apis.guardrail.roles: { id: roleId('guardrail', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

// The control-plane API exposes one delegated scope, used by the UI on behalf of the signed-in user; the user's own
// app roles decide what they see.
var observabilityScopeId = guid('gatewaygovernance-scope', 'observability', 'access')

resource observabilityApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-observability'
  displayName: 'GatewayGovernance ${apis.observability.displayName}'
  signInAudience: 'AzureADMyOrg'
  identifierUris: ['api://${apis.observability.audience}']
  api: {
    requestedAccessTokenVersion: 2
    oauth2PermissionScopes: [
      {
        id: observabilityScopeId
        value: 'Observability.Access'
        type: 'User'
        isEnabled: true
        adminConsentDisplayName: 'Use the control plane as the signed-in user'
        adminConsentDescription: 'Lets the control-plane UI call the control-plane API as the signed-in user.'
        userConsentDisplayName: 'Use the control plane as you'
        userConsentDescription: 'Lets the control-plane UI call the control-plane API as you.'
      }
    ]
  }
  appRoles: [for r in apis.observability.roles: { id: roleId('observability', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
}

// The roles the UI reads from its ID token, which carries the roles of the UI's own registration: assign them here and on
// the control-plane API.
var uiRoles = filter(apis.observability.roles, r => contains(['Observability.Reader', 'Observability.Operator', 'Observability.ContentReader', 'Observability.Replayer'], r.value))

// The UI is a confidential client that authenticates with its workload identity token (federated credential), so no
// client secret exists.
resource controlPlaneUiApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${appPrefix}-control-plane-ui'
  displayName: 'GatewayGovernance Control Plane UI'
  signInAudience: 'AzureADMyOrg'
  web: {
    redirectUris: [controlPlaneUiRedirectUri]
    implicitGrantSettings: { enableAccessTokenIssuance: false, enableIdTokenIssuance: false }
  }
  requiredResourceAccess: [
    {
      resourceAppId: observabilityApp.appId
      resourceAccess: [ { id: observabilityScopeId, type: 'Scope' } ]
    }
    {
      resourceAppId: registryApp.appId
      resourceAccess: [ { id: registryScopeId, type: 'Scope' } ]
    }
  ]
  appRoles: [for r in uiRoles: { id: roleId('controlPlaneUi', r.value), value: r.value, displayName: r.value, description: r.description, allowedMemberTypes: r.members, isEnabled: true }]
  optionalClaims: {
    idToken: [ { name: 'amr', essential: false } ]
  }

  resource workload 'federatedIdentityCredentials@v1.0' = {
    name: '${controlPlaneUiApp.uniqueName}/aks'
    issuer: oidcIssuer
    subject: 'system:serviceaccount:mcp-observability:control-plane-ui'
    audiences: ['api://AzureADTokenExchange']
  }
}

resource registrySp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: registryApp.appId, appRoleAssignmentRequired: true }
resource mcpGatewaySp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: mcpGatewayApp.appId, appRoleAssignmentRequired: true }
resource mcpGatewayAdminSp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: mcpGatewayAdminApp.appId, appRoleAssignmentRequired: true }
resource llmGatewaySp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: llmGatewayApp.appId, appRoleAssignmentRequired: true }
resource llmGatewayAdminSp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: llmGatewayAdminApp.appId, appRoleAssignmentRequired: true }
resource guardrailSp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: guardrailApp.appId, appRoleAssignmentRequired: true }
resource observabilitySp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: observabilityApp.appId, appRoleAssignmentRequired: true }
resource controlPlaneUiSp 'Microsoft.Graph/servicePrincipals@v1.0' = { appId: controlPlaneUiApp.appId }

var servicePrincipals = {
  registry: registrySp.id
  mcpGateway: mcpGatewaySp.id
  mcpGatewayAdmin: mcpGatewayAdminSp.id
  llmGateway: llmGatewaySp.id
  llmGatewayAdmin: llmGatewayAdminSp.id
  guardrail: guardrailSp.id
  observability: observabilitySp.id
  controlPlaneUi: controlPlaneUiSp.id
}

// Service-to-service grants: who calls which API with which role.
var workloadGrants = [
  { principal: 'mcpGateway', api: 'registry', role: 'Registry.Gateway' }
  { principal: 'mcpGateway', api: 'guardrail', role: 'Guardrail.Inspect' }
  { principal: 'llmGateway', api: 'registry', role: 'Registry.Gateway' }
  { principal: 'llmGateway', api: 'guardrail', role: 'Guardrail.Inspect' }
  { principal: 'observability', api: 'registry', role: 'Registry.Reader' }
  { principal: 'registry', api: 'mcpGatewayAdmin', role: 'Gateway.Reconciler' }
  { principal: 'otelCollector', api: 'observability', role: 'Observability.Ingest' }
  { principal: 'otelCollector', api: 'observability', role: 'Observability.Ingest.Workload' }
  { principal: 'stackHealth', api: 'observability', role: 'Observability.HealthReporter' }
  // The in-cluster GitOps apply job (install-cluster.sh); a CI pipeline gets its own identity with this role.
  { principal: 'configApplier', api: 'registry', role: 'Registry.Pipeline' }
]

resource grants 'Microsoft.Graph/appRoleAssignedTo@v1.0' = [for g in workloadGrants: {
  principalId: workloadIdentities[g.principal].principalId
  resourceId: servicePrincipals[g.api]
  appRoleId: roleId(g.api, g.role)
}]

var adminGrants = empty(platformAdminGroupObjectId) ? [] : [
  { api: 'registry', role: 'Registry.Admin' }
  { api: 'mcpGatewayAdmin', role: 'Gateway.Admin' }
  { api: 'llmGatewayAdmin', role: 'LlmGateway.Admin' }
  { api: 'observability', role: 'Observability.Operator' }
  { api: 'controlPlaneUi', role: 'Observability.Operator' }
]

// Tenant-wide consent for the UI's delegated scopes, so users are not asked (and user consent can stay off).
resource uiConsent 'Microsoft.Graph/oauth2PermissionGrants@v1.0' = {
  clientId: controlPlaneUiSp.id
  consentType: 'AllPrincipals'
  resourceId: observabilitySp.id
  scope: 'Observability.Access'
}

resource uiRegistryConsent 'Microsoft.Graph/oauth2PermissionGrants@v1.0' = {
  clientId: controlPlaneUiSp.id
  consentType: 'AllPrincipals'
  resourceId: registrySp.id
  scope: 'Registry.Access'
}

resource admins 'Microsoft.Graph/appRoleAssignedTo@v1.0' = [for g in adminGrants: {
  principalId: platformAdminGroupObjectId
  resourceId: servicePrincipals[g.api]
  appRoleId: roleId(g.api, g.role)
}]

output controlPlaneUiClientId string = controlPlaneUiApp.appId

// Entra v2 access tokens carry the API's application (client) id as aud, so services validate against these ids;
// clients still request tokens with the api:// scope.
output appIds object = {
  registry: registryApp.appId
  mcpGateway: mcpGatewayApp.appId
  mcpGatewayAdmin: mcpGatewayAdminApp.appId
  llmGateway: llmGatewayApp.appId
  llmGatewayAdmin: llmGatewayAdminApp.appId
  guardrail: guardrailApp.appId
  observability: observabilityApp.appId
}
output audiences object = {
  registry: 'api://${apis.registry.audience}'
  mcpGateway: 'api://${apis.mcpGateway.audience}'
  mcpGatewayAdmin: 'api://${apis.mcpGatewayAdmin.audience}'
  llmGateway: 'api://${apis.llmGateway.audience}'
  llmGatewayAdmin: 'api://${apis.llmGatewayAdmin.audience}'
  guardrail: 'api://${apis.guardrail.audience}'
  observability: 'api://${apis.observability.audience}'
}
