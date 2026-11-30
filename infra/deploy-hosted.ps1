<#
.SYNOPSIS
  Deploys the OpenRevenue hosted demo to free Azure tiers (infra/hosted.bicep) and publishes the web app.

.DESCRIPTION
  1. Generates the SQL admin password, JWT key and demo-account password once and keeps them in
     infra/.hosted.local.json (gitignored - never commit it).
  2. Deploys hosted.bicep: Azure SQL free database, Container Apps (scale to zero), Static Web Apps Free,
     Azure OpenAI with two deployments, and an optional budget alert.
  3. Builds the React app against the API URL and uploads it to the Static Web App.

  Re-running is safe: secrets are reused and the deployment is idempotent.

.EXAMPLE
  ./infra/deploy-hosted.ps1 -Image ghcr.io/<owner>/openrevenue-api:latest -BudgetEmail you@example.com
#>
param(
    [string]$ResourceGroup = 'rg-openrevenue',
    [string]$Location = 'centralindia',
    [string]$AiLocation = 'southindia',
    [string]$WebLocation = 'eastasia',
    # GHCR image built by .github/workflows/image.yml. Empty = placeholder image (infrastructure only).
    [string]$Image = '',
    [string]$BudgetEmail = '',
    # Reuse the existing Azure OpenAI account and deployments instead of re-deploying them.
    [switch]$SkipOpenAi,
    [switch]$SkipWeb
)

# Native tools (az, npm) report failures through exit codes, checked by Assert-LastExit. 'Stop' would turn their
# harmless stderr warnings into terminating errors on Windows PowerShell 5.1.
$ErrorActionPreference = 'Continue'
$repoRoot = Split-Path -Parent $PSScriptRoot
$secretsFile = Join-Path $PSScriptRoot '.hosted.local.json'

function Assert-LastExit([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed (exit code $LASTEXITCODE)." }
}

function New-RandomAlphaNumeric([int]$length) {
    $chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'.ToCharArray()
    $bytes = New-Object byte[] $length
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
}

# --- Secrets (generated once, reused on every run) --------------------------------------------------------------
if (Test-Path $secretsFile) {
    $secrets = Get-Content $secretsFile -Raw -ErrorAction Stop | ConvertFrom-Json
    Write-Host "Using secrets from $secretsFile"
} else {
    $secrets = [pscustomobject]@{
        # Upper, lower, digit and symbol for Azure SQL's policy; no ';' or quotes so it is safe in a connection string.
        sqlAdminPassword = 'Or#7' + (New-RandomAlphaNumeric 28)
        jwtSigningKey    = New-RandomAlphaNumeric 64
        # Meets ASP.NET Identity's default rules (upper, lower, digit, symbol, 8+ characters).
        demoPassword     = 'Demo-' + (New-RandomAlphaNumeric 6) + '-9!'
    }
    $secrets | ConvertTo-Json | Set-Content -Path $secretsFile -Encoding utf8 -ErrorAction Stop
    Write-Host "Generated secrets in $secretsFile (gitignored)."
}

# --- Infrastructure ---------------------------------------------------------------------------------------------
az group create --name $ResourceGroup --location $Location --output none --only-show-errors
Assert-LastExit 'Creating the resource group'

$apiImage = if ($Image) { $Image } else { 'mcr.microsoft.com/k8se/quickstart:latest' }
$apiPort = if ($Image) { 8080 } else { 80 }
$parameters = @{
    '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
    contentVersion = '1.0.0.0'
    parameters     = @{
        location         = @{ value = $Location }
        aiLocation       = @{ value = $AiLocation }
        webLocation      = @{ value = $WebLocation }
        apiImage         = @{ value = $apiImage }
        apiTargetPort    = @{ value = $apiPort }
        sqlAdminPassword = @{ value = $secrets.sqlAdminPassword }
        jwtSigningKey    = @{ value = $secrets.jwtSigningKey }
        demoPassword     = @{ value = $secrets.demoPassword }
        budgetEmail      = @{ value = $BudgetEmail }
        deployOpenAi     = @{ value = (-not $SkipOpenAi) }
    }
}
# Secure values go through a temp file (deleted right after) rather than the command line.
$parametersFile = Join-Path ([System.IO.Path]::GetTempPath()) ("openrevenue-params-" + [guid]::NewGuid() + '.json')
try {
    $parameters | ConvertTo-Json -Depth 5 | Set-Content -Path $parametersFile -Encoding utf8 -ErrorAction Stop
    Write-Host "Deploying hosted.bicep to $ResourceGroup (image: $apiImage) - this takes a few minutes..."
    az deployment group create --resource-group $ResourceGroup --name openrevenue-hosted `
        --template-file (Join-Path $PSScriptRoot 'hosted.bicep') --parameters "@$parametersFile" --output none --only-show-errors
    Assert-LastExit 'Deploying hosted.bicep'
} finally {
    Remove-Item $parametersFile -ErrorAction SilentlyContinue
}

$outputs = az deployment group show --resource-group $ResourceGroup --name openrevenue-hosted --query properties.outputs --output json --only-show-errors | ConvertFrom-Json
Assert-LastExit 'Reading deployment outputs'
$apiUrl = $outputs.apiUrl.value
$webUrl = $outputs.webUrl.value
$webAppName = $outputs.webAppName.value

# --- Web app ----------------------------------------------------------------------------------------------------
if (-not $SkipWeb) {
    Push-Location (Join-Path $repoRoot 'src/web')
    try {
        if (-not (Test-Path node_modules)) { npm ci --no-audit --no-fund; Assert-LastExit 'npm ci' }
        $env:VITE_API_BASE_URL = $apiUrl
        $env:VITE_DEMO_PASSWORD_AUTOFILL = 'false' # demo accounts use the generated password here
        npm run build
        Assert-LastExit 'Building the web app'
        $env:SWA_CLI_DEPLOYMENT_TOKEN = az staticwebapp secrets list --name $webAppName --resource-group $ResourceGroup --query properties.apiKey --output tsv --only-show-errors
        Assert-LastExit 'Reading the Static Web App deployment token'
        npx --yes @azure/static-web-apps-cli@2 deploy ./dist --env production
        Assert-LastExit 'Uploading the web app'
    } finally {
        Remove-Item Env:VITE_API_BASE_URL -ErrorAction SilentlyContinue
        Remove-Item Env:VITE_DEMO_PASSWORD_AUTOFILL -ErrorAction SilentlyContinue
        Remove-Item Env:SWA_CLI_DEPLOYMENT_TOKEN -ErrorAction SilentlyContinue
        Pop-Location
    }
}

Write-Host ''
Write-Host "Web app: $webUrl"
Write-Host "API:     $apiUrl"
Write-Host "Sign in as admin@northwind.test with the demoPassword in $secretsFile"
if (-not $Image) { Write-Host 'The API is still the placeholder image: re-run with -Image ghcr.io/<owner>/openrevenue-api:latest.' }
