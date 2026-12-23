// A single-region test environment: the production design at the smallest sizes. Same private endpoints, firewall and
// Entra-only authentication; fewer nodes, no zone-redundant database, a single-node audit store and a public (but
// address-restricted) AKS API server so the install can run from an operator workstation.
using 'main.bicep'

param namePrefix = 'ggdev'

// Your public address (curl -s https://api.ipify.org), as CIDR. deploy.sh fills this in when it is empty.
param operatorIpRanges = []
param operatorPrincipalId = ''

param privateCluster = false
param aksTier = 'Free'
param aksVmSize = 'Standard_D4ds_v5'
param aksMinNodes = 2
param aksMaxNodes = 4

param postgresSku = 'Standard_B2s'
param postgresTier = 'Burstable'
param postgresZoneRedundant = false
param postgresGeoBackup = false

param redisSku = 'Balanced_B1'
param adxSku = 'Dev(No SLA)_Standard_E2a_v4'
param auditRetentionYears = 6

// Alerts at 50, 80 and 100 percent of actual spend, and when the month's forecast passes 100 percent (a test
// environment left running forecasts well past this within a day).
param monthlyBudget = 300

// CI on GitHub-hosted runners pushes over the registry's public endpoint (Entra-authenticated).
param acrPublicPush = true
