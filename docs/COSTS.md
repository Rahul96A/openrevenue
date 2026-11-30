# Cost notes

**Target: a full demo for well under $1, with a hard ceiling of $10 on the Azure bill.**

## What can cost money

| Component | Cost |
| --- | --- |
| Everything in docker compose (API, web, Postgres + pgvector, Mailpit, Hangfire) | $0 — runs locally |
| Stripe | $0 — test mode only; live keys are refused |
| Azure OpenAI (only when `AI_MODE=Azure`) | pay per token; no fixed fee for an S0 account with standard deployments |

Mock mode (the default) never calls Azure: `ai_usage` still records each call with its token estimate, at $0.

## The guard

`AiCostGuard` wraps every chat and embedding call:

- **Before** the call it computes the worst case — prompt tokens plus the full `max_output_tokens` (600) at the
  model's output rate — and refuses the call if that could push today's spend past **$0.75** or total spend past
  **$8.00**. Concurrent calls reserve their worst case, so parallel requests can't jointly overshoot.
- **After** the call it records the provider-reported tokens (or an estimate if none are reported) and the exact cost.
- **Identical prompts within 24 hours** come from the Postgres cache for $0.
- Tool loops stop after 4 model round trips per message.

So the Azure bill is bounded by the total cap ($8) plus at most one in-flight call. The Bicep template adds a $10
budget **alert** as a second line of defence (Azure budgets notify; they don't stop spend).

## What a demo uses (gpt-4.1-mini rates)

Estimates for Azure, from the agents' system prompts, tool schemas (roughly 150–250 tokens per tool, sent on every
call) and typical tool payloads. Mock mode records smaller numbers (about 150–450 input tokens per call) because it
doesn't send tool schemas; after a demo, `ai_usage` shows the real counts.

| Action | Model calls | Tokens (in / out) | Cost |
| --- | --- | --- | --- |
| Quote Copilot drafts a quote (find deal → price → answer) | 3 | ~4,500 / ~350 | ~$0.0024 |
| Closing Agent answers a question (search → answer) | 2 + 1 embedding | ~2,800 / ~200 | ~$0.0015 |
| Billing Agent "What do I owe?" + "Pay it" | 4 | ~4,000 / ~300 | ~$0.0021 |
| Data Q&A "MRR trend last 6 months" (report table in context) | 2 | ~3,500 / ~200 | ~$0.0017 |
| Collections run (8 drafts) | 8 | ~4,000 / ~2,400 | ~$0.0054 |
| Renewal signals (12 briefs) | 12 | ~5,000 / ~1,500 | ~$0.0044 |
| Embedding the seed (14 FAQ chunks + ~300 notes) | ~10 batches | ~25,000 / — | ~$0.0005 |
| **Whole 10-minute demo script** | ~35 | ~50,000 / ~5,000 | **≈ $0.02–0.04** |

Even with generous rehearsal, a day of demos stays far below the $0.75 daily cap, and the $8 total cap allows
hundreds of full runs. The admin header badge (**AI spend: $x.xx / $8.00**) shows the running total; the tooltip
shows today's spend, call count and cache hits.

## Keeping it low

- Use a mini/nano chat model; larger models multiply costs by 10–30×. If you change models, add their rates to
  `AI:Rates` first (the API refuses to start in Azure mode otherwise).
- Keep deployment capacity small (10–20K tokens/min): it also caps burst spend.
- Lower `AI_MAX_OUTPUT_TOKENS` if answers are longer than you need.
- The nightly signals and daily collections jobs only call the model for flagged accounts / overdue invoices (at
  most 12 and 8 per run); disable them by setting their crons to a far-future schedule if you don't need them.
- Delete the resource group when you're done: `az group delete -n rg-openrevenue`.
