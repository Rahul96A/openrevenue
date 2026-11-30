# Connecting Azure OpenAI

OpenRevenue runs every agent in **Mock mode** by default: deterministic, offline and free. Switching to Azure OpenAI
takes one resource with two deployments and five values in `.env`. Spend is capped by `AiCostGuard` ($0.75 a day,
$8.00 in total by default), and Azure itself has no fixed monthly fee for this setup — you pay per token.

## What you need

| Item | Recommendation | Why |
| --- | --- | --- |
| Azure OpenAI resource | one `S0` account in a region that offers both models | the only paid resource |
| Chat deployment | a mini-class model, e.g. **gpt-4.1-mini** (or gpt-4.1-nano) | cheap, supports tool calling and JSON output. gpt-4o-mini no longer accepts new deployments; an existing one still works. |
| Embeddings deployment | **text-embedding-3-small** | OpenRevenue stores 1536-dimension vectors |

The models' **names** (not just the deployment names) matter: `AiCostGuard` prices every call with the per-model rates
in `src/backend/src/OpenRevenue.Api/appsettings.json` (`AI:Rates`). The API refuses to start in Azure mode if the
chat or embeddings model has no rate, so spend can never be unpriced.

## Option A — Bicep (2 commands)

```bash
az login
az group create -n rg-openrevenue -l swedencentral
az deployment group create -g rg-openrevenue -f infra/main.bicep -p budgetEmail=you@example.com
```

The template creates the account, a `chat` deployment (gpt-4.1-mini, 20K tokens/min) and an `embeddings` deployment
(text-embedding-3-small), plus a $10/month **budget alert** on the resource group. (Azure budgets only alert; the hard
stop is `AiCostGuard`.) Parameters: `location`, `chatModelName`, `chatModelVersion`, `chatCapacityK`,
`embeddingCapacityK`, `budgetAmountUsd`. Read the outputs and the key:

```bash
az deployment group show -g rg-openrevenue -n main --query properties.outputs
az cognitiveservices account keys list -g rg-openrevenue -n <accountName> --query key1 -o tsv
```

If a model or version isn't offered in your region, pick another region or pass `chatModelVersion=…`; the
[model availability table](https://learn.microsoft.com/azure/ai-foundry/openai/concepts/models) lists them.

## Option B — portal

1. In the Azure portal create an **Azure OpenAI** resource (pricing tier Standard S0).
2. Open it in **Azure AI Foundry** → **Deployments** → **Deploy model**:
   - `gpt-4.1-mini` (Global Standard), name it e.g. `chat`;
   - `text-embedding-3-small` (Global Standard), name it e.g. `embeddings`.
   Lower the tokens-per-minute limit to something small (10–20K): it also limits burst spend.
3. From **Keys and Endpoint**, copy the endpoint (`https://<name>.openai.azure.com/`) and one key.

## Configure OpenRevenue

Edit `.env` (never commit it — it's in `.gitignore`):

```bash
AI_MODE=Azure
AZURE_OPENAI_ENDPOINT=https://<your-resource>.openai.azure.com/
AZURE_OPENAI_API_KEY=<key>
AZURE_OPENAI_CHAT_DEPLOYMENT=chat
AZURE_OPENAI_EMBEDDING_DEPLOYMENT=embeddings
AZURE_OPENAI_CHAT_MODEL=gpt-4.1-mini
AZURE_OPENAI_EMBEDDING_MODEL=text-embedding-3-small
# optional guard settings
AI_DAILY_CAP_USD=0.75
AI_TOTAL_CAP_USD=8.00
AI_MAX_OUTPUT_TOKENS=600
```

Restart the API: `docker compose up -d api`.

Running the API outside Docker? Use user-secrets instead of `.env`:

```bash
cd src/backend/src/OpenRevenue.Api
dotnet user-secrets set "AI:Mode" "Azure"
dotnet user-secrets set "AI:Endpoint" "https://<your-resource>.openai.azure.com/"
dotnet user-secrets set "AI:ApiKey" "<key>"
dotnet user-secrets set "AI:ChatDeployment" "chat"
dotnet user-secrets set "AI:EmbeddingDeployment" "embeddings"
```

OpenRevenue calls Azure OpenAI's OpenAI-compatible **v1 API** (`<endpoint>/openai/v1/`) with the deployment name as
the model, through `Microsoft.Extensions.AI`. No other Azure service is used.

## Check that it works

1. `docker compose logs api | grep "AI mode"` → `AI mode Azure (gpt-4.1-mini); caps $0.75/day, $8.00 total; max 600 output tokens per call`.
2. Sign in as `admin@northwind.test`: the header badge reads **AI spend: $0.00 / $8.00** without "mock".
3. **Ask AI → Data Q&A → "MRR trend last 6 months"**. The answer no longer starts with "(mock)", and the badge moves
   by a fraction of a cent.
4. Re-index the knowledge base with real embeddings: **Catalog → Knowledge base → Re-index**. Notes are re-embedded
   by the half-hourly job; switching modes leaves old mock vectors in place until a reset, so after switching run
   **Home → Reset demo data** for clean retrieval.
5. `ai_usage` holds one row per call (`docker compose exec postgres psql -U openrevenue -c "select agent, model, input_tokens, output_tokens, cost_usd, cached from ai_usage order by created_at desc limit 10"`).

## Troubleshooting

| Symptom | Fix |
| --- | --- |
| API won't start: "AI:Mode is Azure but … is missing" | Set all of endpoint, key, chat deployment and embeddings deployment. |
| API won't start: "AI:Rates must include …" | `AZURE_OPENAI_CHAT_MODEL` / `…_EMBEDDING_MODEL` must match a key in `AI:Rates`; add a rate for a new model. |
| Chat shows "The assistant ran into a problem" and logs 401 | Wrong key or endpoint. |
| Logs 404 / `DeploymentNotFound` | The deployment name in `.env` doesn't match the one in Foundry. |
| Logs 429 | The deployment's tokens-per-minute limit; raise it or retry. |
| "AI budget reached" | A cap was hit. The daily cap resets at 00:00 UTC; raise `AI_DAILY_CAP_USD` / `AI_TOTAL_CAP_USD` deliberately. Spend history is never reset by demo resets. |
| Retrieval looks random after switching modes | Old mock embeddings: reset demo data (or re-index) as above. |

## Prices

Rates in `appsettings.json` are list prices at the time of writing (USD per million tokens):

| Model | Input | Output |
| --- | --- | --- |
| gpt-4o-mini | 0.15 | 0.60 |
| gpt-4.1-mini | 0.40 | 1.60 |
| gpt-4.1-nano | 0.10 | 0.40 |
| text-embedding-3-small | 0.02 | — |

Check the [Azure OpenAI pricing page](https://azure.microsoft.com/pricing/details/cognitive-services/openai-service/)
for your region and update `AI:Rates` if they differ — the guard is only as accurate as these numbers.
See [COSTS.md](COSTS.md) for what a demo actually spends.
