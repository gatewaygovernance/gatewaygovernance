// Production: the defaults in main.bicep (private API server, zone-redundant data services, three nodes minimum).
// Run the install from a host in the VNet (or a self-hosted runner), or through az aks command invoke.
using 'main.bicep'

param namePrefix = 'ggprod'
param clusterAdminGroupObjectIds = []
param postgresAdminGroup = {}

// Set to the expected monthly spend; alerts go to budgetContactEmails (default: the operator who deploys).
param monthlyBudget = 0
param budgetContactEmails = []
