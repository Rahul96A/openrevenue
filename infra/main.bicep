// OpenRevenue — the only paid Azure resource: one Azure OpenAI account with a mini chat deployment and a small
// embeddings deployment, plus a resource-group budget alert. Everything else runs locally with docker compose.
// (hosted.bicep reuses this template as a module and adds free-tier hosting around it.)
//
//   az group create -n rg-openrevenue -l swedencentral
//   az deployment group create -g rg-openrevenue -f infra/main.bicep -p budgetEmail=you@example.com
//
// Then copy the outputs into .env (AZURE_OPENAI_ENDPOINT, deployment names) and fetch the key with
//   az cognitiveservices account keys list -g rg-openrevenue -n <accountName> --query key1 -o tsv

@description('Azure region with the models you want (check model availability for your subscription).')
param location string = resourceGroup().location

@description('Globally unique name for the Azure OpenAI account (also its subdomain).')
param accountName string = 'oai-openrevenue-${uniqueString(resourceGroup().id)}'

@description('Chat model (a mini-class model keeps costs low). Must match AI:ChatModel and have a rate in AI:Rates.')
param chatModelName string = 'gpt-4.1-mini'
param chatModelVersion string = '2025-04-14'

@description('Embeddings model; OpenRevenue stores 1536-dimension vectors.')
param embeddingModelName string = 'text-embedding-3-small'
param embeddingModelVersion string = '1'

@description('Embeddings deployment type. Many regions now offer text-embedding-3-small only as GlobalStandard.')
@allowed(['GlobalStandard', 'DataZoneStandard', 'Standard'])
param embeddingSkuName string = 'GlobalStandard'

@description('Deployment capacity in thousands of tokens per minute. Small values cap burst spend too.')
@minValue(1)
param chatCapacityK int = 20
@minValue(1)
param embeddingCapacityK int = 20

@description('Monthly budget alert for the resource group in USD (an alert, not a hard stop — AiCostGuard is the hard stop).')
param budgetAmountUsd int = 10

@description('Email address for budget alerts. Leave empty to skip the budget.')
param budgetEmail string = ''

@description('First day of the budget period (YYYY-MM-01). Defaults to the current month.')
param budgetStartDate string = '${utcNow('yyyy-MM')}-01'

resource account 'Microsoft.CognitiveServices/accounts@2024-10-01' = {
  name: accountName
  location: location
  kind: 'OpenAI'
  sku: { name: 'S0' }
  properties: {
    customSubDomainName: accountName
    publicNetworkAccess: 'Enabled'
    disableLocalAuth: false // OpenRevenue authenticates with an API key from .env / user-secrets
  }
}

resource chat 'Microsoft.CognitiveServices/accounts/deployments@2024-10-01' = {
  parent: account
  name: 'chat'
  sku: { name: 'GlobalStandard', capacity: chatCapacityK }
  properties: {
    model: { format: 'OpenAI', name: chatModelName, version: chatModelVersion }
    versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
  }
}

resource embeddings 'Microsoft.CognitiveServices/accounts/deployments@2024-10-01' = {
  parent: account
  name: 'embeddings'
  sku: { name: embeddingSkuName, capacity: embeddingCapacityK }
  properties: {
    model: { format: 'OpenAI', name: embeddingModelName, version: embeddingModelVersion }
  }
  dependsOn: [chat] // deployments on one account are created one at a time
}

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = if (!empty(budgetEmail)) {
  name: 'openrevenue-monthly'
  properties: {
    category: 'Cost'
    amount: budgetAmountUsd
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStartDate }
    notifications: {
      actual50: { enabled: true, operator: 'GreaterThan', threshold: 50, contactEmails: [budgetEmail], thresholdType: 'Actual' }
      actual90: { enabled: true, operator: 'GreaterThan', threshold: 90, contactEmails: [budgetEmail], thresholdType: 'Actual' }
      forecast100: { enabled: true, operator: 'GreaterThan', threshold: 100, contactEmails: [budgetEmail], thresholdType: 'Forecasted' }
    }
  }
}

output endpoint string = account.properties.endpoint
output accountName string = account.name
output chatDeployment string = chat.name
output embeddingDeployment string = embeddings.name
