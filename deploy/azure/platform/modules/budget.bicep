// Monthly cost budget for the platform's resource group. Azure budgets alert; they never stop or delete resources, so
// the forecast alert is the cue to run scripts/teardown.sh on a test environment that was left running.

@description('Budget name.')
param name string

@description('Monthly amount in the billing currency (above 0).')
param amount int

@description('Addresses the alerts go to.')
@minLength(1)
param contactEmails array

@description('First day of the current month (yyyy-MM-01); budgets start on a month boundary.')
param startDate string

var thresholds = [
  { key: 'actual50', type: 'Actual', percent: 50 }
  { key: 'actual80', type: 'Actual', percent: 80 }
  { key: 'actual100', type: 'Actual', percent: 100 }
  { key: 'forecast100', type: 'Forecasted', percent: 100 }
]

resource budget 'Microsoft.Consumption/budgets@2024-08-01' = {
  name: name
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: { startDate: startDate }
    notifications: toObject(thresholds, t => t.key, t => {
      enabled: true
      operator: 'GreaterThan'
      threshold: t.percent
      thresholdType: t.type
      contactEmails: contactEmails
    })
  }
}
