// Federates each workload identity with its Kubernetes service account (AKS workload identity), and the CI identity
// with the repository's main-branch workflow (GitHub OIDC), so no workload or pipeline holds a client secret.

@description('Short prefix for resource names.')
param namePrefix string

@description('Workloads: { name, namespace, serviceAccount }.')
param workloads array

@description('AKS OIDC issuer URL.')
param issuer string

@description('CI identity name, or empty for none.')
param ciIdentityName string = ''

@description('GitHub repository (owner/name) whose main-branch workflows the CI identity trusts.')
param githubRepository string = ''

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = [for w in workloads: {
  name: '${namePrefix}-${w.name}-id'
}]

resource credentials 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = [for (w, i) in workloads: {
  parent: identities[i]
  name: 'aks'
  properties: {
    issuer: issuer
    subject: 'system:serviceaccount:${w.namespace}:${w.serviceAccount}'
    audiences: ['api://AzureADTokenExchange']
  }
}]

resource ci 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = if (!empty(ciIdentityName)) {
  name: ciIdentityName
}

resource ciCredential 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = if (!empty(ciIdentityName)) {
  parent: ci
  name: 'github-main'
  properties: {
    issuer: 'https://token.actions.githubusercontent.com'
    subject: 'repo:${githubRepository}:ref:refs/heads/main'
    audiences: ['api://AzureADTokenExchange']
  }
}
