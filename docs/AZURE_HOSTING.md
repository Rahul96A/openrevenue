# Hosting the demo on free Azure tiers

OpenRevenue runs locally with `docker compose`. To share a live demo, `infra/hosted.bicep` puts the same app on Azure
services that are free at demo scale. The only metered service is Azure OpenAI, and the in-app cost guard caps it.

```mermaid
flowchart LR
  B[Browser] -->|HTTPS| SWA[Static Web Apps Free<br/>React SPA]
  B -->|HTTPS · REST, SSE, SignalR| ACA[Container Apps<br/>API · scale to zero]
  ACA --> SQL[(Azure SQL Database<br/>free offer · serverless)]
  ACA -->|AiCostGuard| AOAI[Azure OpenAI<br/>gpt-4.1-mini + text-embedding-3-small]
  GH[GitHub Actions] -->|image| GHCR[ghcr.io<br/>public image]
  GHCR --> ACA
```

| Piece | Azure service and tier | What it costs |
| --- | --- | --- |
| Web app | Static Web Apps **Free** | $0 |
| API | Container Apps, Consumption plan, 0.5 vCPU / 1 GiB, **min 0 / max 1 replica** | $0 within the monthly free grant (180,000 vCPU-seconds, 360,000 GiB-seconds and 2 million requests): about 100 active hours a month. An idle app scales to zero and isn't billed. |
| Database | Azure SQL Database **free offer** (General Purpose serverless, up to 32 GB) | $0. The monthly allowance is 100,000 vCore-seconds (about 55 hours online at the 0.5 vCore minimum). The database pauses an hour after its last query (the only delay the free offer allows). When the allowance runs out, it **pauses until next month instead of billing** (`freeLimitExhaustionBehavior: AutoPause`). |
| Logs | none (no Log Analytics workspace) | $0. You can still stream logs with `az containerapp logs show`. |
| Container image | GitHub Container Registry, public package | $0 |
| Email | none. Emails are captured in the in-app **Outbox** (`Email:Delivery=Outbox`). | $0, and nobody is ever emailed |
| AI | Azure OpenAI S0 with two pay-per-token deployments | Fractions of a cent per demo. `AiCostGuard` stops calls at **$0.75 a day / $8.00 in total**. |
| Budget alert | Cost Management budget on the resource group ($10/month) | $0 |

> The free grants are per subscription. If other apps in the same subscription already use the Container Apps grant
> or the free SQL database offer, this app's usage is billed at normal rates (for Container Apps, about
> $0.04 per active hour at this size). A forgotten open tab can't keep the API running, because the web app closes
> its live-update socket after two minutes in the background.

## What changes compared with docker compose

- **Database provider.** The API runs with `Database:Provider=SqlServer`. It uses SQL Server migrations from
  `OpenRevenue.Migrations.SqlServer`, Azure SQL's native `VECTOR(1536)` type and `VECTOR_DISTANCE` for retrieval,
  LIKE-based CRM search, and Hangfire on SQL Server. The EF connection retries while a paused database resumes (error 40613).
  The same integration test suite runs against SQL Server 2025 in CI (`OPENREVENUE_TEST_DB=SqlServer`).
- **Email outbox.** Staff see every email the app would have sent on the **Outbox** page in the sidebar. This includes
  quote links, invoices, collection reminders and portal sign-in links. The links work, so the demo script runs
  unchanged: wherever it says "Mailpit", use **Outbox**. Outbox mode is for demos only: staff can open customers'
  sign-in links there.
- **Cold starts.** After a quiet period, the first request starts a container (a few seconds). If the database was
  paused, it also waits for it to resume (up to a minute). Open the app a minute before you present.
- **Background jobs** (billing run, collections drafts, renewal signals, re-indexing) run only while the API is awake.
  Use the "run now" buttons in the app during a demo: **Run billing**, **Draft reminders now**, **Refresh signals**.
- **Demo password.** The deploy script generates a password for all seeded accounts instead of the public `Demo123!`,
  because the site is on the internet. It's stored in `infra/.hosted.local.json`.

## Deploy

Prerequisites: Azure CLI (`az login`), Node 20+, and this repository on GitHub (the image is built by Actions).

1. **Build the API image.** Every push to `main` runs `.github/workflows/image.yml`, which pushes
   `ghcr.io/<owner>/openrevenue-api:latest`. From a public repository the package is public too, so Container Apps
   pulls it without registry credentials. If yours is private, make the package public once in GitHub → your profile →
   **Packages** → `openrevenue-api` → **Package settings** → **Change visibility**.
2. **Deploy everything.** Run from the repository root:

   ```powershell
   ./infra/deploy-hosted.ps1 -Image ghcr.io/<owner>/openrevenue-api:latest -BudgetEmail you@example.com
   ```

   The script:
   - generates the SQL password, the JWT key and the demo password in `infra/.hosted.local.json` (gitignored);
   - deploys `hosted.bicep` into `rg-openrevenue` (Central India for SQL and Container Apps, South India for Azure
     OpenAI, East Asia for the Static Web App resource);
   - builds the SPA with `VITE_API_BASE_URL` set to the API URL;
   - uploads the SPA with the Static Web Apps CLI.

   It prints both URLs at the end. Change regions with `-Location`, `-AiLocation` and `-WebLocation`. Re-running is
   safe. Add `-SkipOpenAi` on later runs: Azure's risk checks can refuse re-deploying unchanged model deployments, and
   the switch reuses the existing account and deployments instead. Picking a demo account on the hosted sign-in page
   fills in only the email, because the password isn't the public `Demo123!`.
3. **Sign in** at the web URL as `admin@northwind.test` with the `demoPassword` from `infra/.hosted.local.json`. On
   first start the API creates the schema, seeds the Northwind demo tenant and embeds the knowledge base (about
   $0.0005 of Azure OpenAI).

To ship a new version, push to `main` and wait for the image workflow. Then run
`az containerapp update -g rg-openrevenue -n openrevenue-api --image ghcr.io/<owner>/openrevenue-api:latest`, or re-run
the script with `-SkipOpenAi`; also re-run the script when the web app changed.

## Check it

| Check | Command or place |
| --- | --- |
| API health (also wakes it) | `curl https://<api>/health` → `Healthy` |
| Mode | `curl https://<api>/api/system/info` → `"aiMode":"Azure","emailOutbox":true` |
| AI spend | the header badge: **AI spend: $0.0x / $8.00** |
| Logs | `az containerapp logs show -g rg-openrevenue -n openrevenue-api --follow` |
| SQL free allowance left | Azure portal → SQL database → **Overview** → *Free amount remaining* |

### Golden paths against the hosted site

The Playwright suite runs against the deployment too. It resets the demo data first, and real AI calls cost about
$0.005 per run:

```powershell
cd e2e
$env:E2E_PASSWORD = (Get-Content ..\infra\.hosted.local.json -Raw | ConvertFrom-Json).demoPassword
$env:BASE_URL = '<web url>'; $env:API_URL = '<api url>'; $env:E2E_EMAIL = 'outbox'; $env:E2E_AI = 'azure'
npx playwright test
```

With `E2E_AI=azure`, the tests check the cards produced by the agents' tool calls instead of Mock mode's fixed wording.

## Tear down

```powershell
az group delete -n rg-openrevenue --yes
```

This removes everything, including the Azure OpenAI account. Azure keeps a deleted Azure OpenAI account in a
soft-deleted state for 48 hours. To reuse the same name sooner, run
`az cognitiveservices account purge -g rg-openrevenue -n <account> -l southindia`.

## Security notes

- Secrets (SQL connection string, JWT key, demo password, Azure OpenAI key) are Container Apps secrets. None of them
  is in the repository or the image.
- The SQL server allows connections from Azure services, because Consumption Container Apps have no fixed outbound IP.
  SQL authentication over TLS 1.2 is still required.
- The API accepts browser calls only from the Static Web App origin (CORS) and never uses cookies; it authenticates
  with bearer tokens.
- Stripe stays in test mode (no keys are configured, so the built-in test checkout is used). Webhook targets are
  checked against private networks.
