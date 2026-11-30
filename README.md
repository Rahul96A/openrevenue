# OpenRevenue

**Open-source quote-to-cash platform with a lightweight CRM and AI agents** — configure-price-quote, approvals,
e-signature, contracts, subscription billing, invoices, online payments, revenue reporting and six AI agents
(Quote Copilot, Closing Agent, Billing Agent, Collections, Renewal signals, Data Q&A). Self-hosted with
`docker compose`; the only paid dependency is an optional Azure OpenAI deployment, capped by a built-in cost guard.

- **Run it:** the quick start below (about 5 minutes, no Azure account needed in Mock mode).
- **Demo it:** [`docs/DEMO_SCRIPT.md`](docs/DEMO_SCRIPT.md) — the whole quote-to-cash story in under 10 minutes.
- **Connect Azure OpenAI:** [`docs/AZURE_OPENAI.md`](docs/AZURE_OPENAI.md) · **What it costs:** [`docs/COSTS.md`](docs/COSTS.md)
- **Host a live demo on free Azure tiers** (Azure SQL free offer, Container Apps scale-to-zero, Static Web Apps Free):
  [`docs/AZURE_HOSTING.md`](docs/AZURE_HOSTING.md)

> MIT licensed. OpenRevenue is an independent project. Its name, branding, UI and copy are its own.

## Quick start (under 5 minutes)

Prerequisites: Docker Desktop (or Docker Engine with Compose v2). Nothing else — no .NET, Node or Azure needed.

```bash
cp .env.example .env    # defaults run everything in AI Mock mode ($0)
# optional: set AI_MODE=Azure plus your endpoint, key and deployment names (see docs/AZURE_OPENAI.md)
docker compose up --build
```

Then open **http://localhost:5173** and sign in with one of the demo accounts below (the sign-in page lists them).
The first build takes a few minutes; later starts take seconds.

| What | URL |
| --- | --- |
| Web app | http://localhost:5173 |
| API reference (Scalar) | http://localhost:5180/scalar |
| OpenAPI document | http://localhost:5180/openapi/v1.json |
| Mailpit (all outgoing email) | http://localhost:8125 |
| Health | http://localhost:5180/health |

On first start the API applies migrations and seeds the **Northwind Demo** tenant. Sessions survive restarts: without
`JWT_SIGNING_KEY`, compose generates a signing key once and keeps it on the `apikeys` volume. Set your own key for any
shared deployment. `docker compose down -v` deletes the database and that key.

Host ports are bound to `127.0.0.1`, and their defaults avoid the usual 5432/5080/8025 so the stack can run beside
other local projects. If one still clashes, change `WEB_PORT`, `API_PORT`, `MAILPIT_PORT` or `POSTGRES_PORT` in `.env`.

### Demo accounts

All demo accounts use the password **`Demo123!`**. These are demo data only.

| Persona | Email | Role |
| --- | --- | --- |
| Avery Admin | `admin@northwind.test` | Admin |
| Sam Rivera | `sam.rivera@northwind.test` | Sales rep |
| Jordan Lee | `jordan.lee@northwind.test` | Sales rep |
| Morgan Patel | `finance@northwind.test` | Finance |
| Riley Chen (Acme) | `buyer@acme.test` | Customer portal |
| Casey Nguyen (Globex) | `ap@globex.test` | Customer portal |
| Drew Okafor (Initech) | `ops@initech.test` | Customer portal |

## Architecture

```mermaid
flowchart LR
    subgraph Clients
      W[React 19 SPA<br/>staff app · customer portal<br/>public quote & pay pages]
      X[External AI client<br/>MCP, read-only]
    end
    subgraph Docker["docker compose (local)"]
      N[nginx :5173<br/>static SPA + reverse proxy]
      subgraph API["ASP.NET Core 10 API"]
        E[Minimal API endpoints<br/>JWT · role policies · rate limits]
        H[Application handlers<br/>validators · domain rules]
        AG[Agent runtime<br/>typed tools · SSE streaming<br/>tool calls → activity log]
        G[AiCostGuard<br/>caps · pricing · 24h cache]
        J[Hangfire jobs<br/>billing · renewals · collections<br/>signals · indexing · webhooks]
        R[SignalR hub<br/>live updates]
      end
      P[(PostgreSQL 16 + pgvector<br/>data · ai_usage · ai_cache<br/>embeddings · Hangfire)]
      M[Mailpit<br/>SMTP sink]
    end
    AOAI[(Azure OpenAI<br/>mini chat + embeddings<br/>only when AI_MODE=Azure)]
    MOCK[Mock models<br/>deterministic, $0]
    ST[(Stripe<br/>test mode, optional)]
    WH[Your webhook endpoints<br/>HMAC-signed]
    W --> N --> E
    X --> E
    E --> H --> P
    E --> AG --> H
    AG --> G
    G -->|AI_MODE=Azure| AOAI
    G -->|AI_MODE=Mock| MOCK
    J --> H
    H --> M
    H --> R --> W
    H -. checkout + webhook .-> ST
    J -. events .-> WH
```

Backend layout (Clean Architecture):

```
src/backend
├─ src/OpenRevenue.Domain          entities, value objects (Money), roles — no dependencies
├─ src/OpenRevenue.Application     use-case handlers (commands/queries), DTO records, validators, ports
├─ src/OpenRevenue.Infrastructure  EF Core (Postgres or SQL Server), Identity, JWT, tenancy, seeding, integrations
├─ src/OpenRevenue.Migrations.SqlServer  EF migrations for Database:Provider=SqlServer (Azure SQL)
├─ src/OpenRevenue.Api             Minimal API endpoints, auth policies, OpenAPI/Scalar, SSE, SignalR, MCP
├─ tests/OpenRevenue.UnitTests     pure domain/application rules (pricing, billing, reports, AI guard, webhooks)
└─ tests/OpenRevenue.Api.Tests     xUnit + Testcontainers: the real API against Postgres (pgvector) or SQL Server 2025
src/web                            React 19 + Vite SPA, typed client generated from OpenAPI (orval)
e2e/                               Playwright golden paths against the compose stack
infra/main.bicep                   optional: the one paid Azure resource (Azure OpenAI) + a budget alert
infra/hosted.bicep                 optional: the whole app on free Azure tiers (deploy with infra/deploy-hosted.ps1)
```

Key cross-cutting rules:

- **Multi-tenancy**: single database. Every tenant-owned entity implements `ITenantEntity`, and a named EF Core
  query filter scopes every query to the tenant in the caller's JWT (`tenant_id` claim). A missing tenant matches
  nothing (fail closed), and cross-tenant inserts are rejected in `AuditingInterceptor`.
- **Auditing & soft delete**: `CreatedAt/By`, `UpdatedAt/By` are stamped automatically. Deletes become soft deletes,
  which a second named query filter hides.
- **Money**: `decimal(18,2)` by convention plus an ISO-4217 currency code.
- **Endpoints stay thin**: they dispatch a request through `ISender`, which runs FluentValidation validators and
  then the single handler. Expected failures map to RFC 7807 problem details.
- **Search**: companies, contacts, deals and timeline entries each have a stored, generated `tsvector` column
  (GIN-indexed, `simple` config). Global search runs prefix queries against them (`acm cor` → `acm:* & cor:*`).
  Queries of three or more words also show **Similar notes · AI**: timeline notes found by meaning (pgvector embeddings).
- **Timeline**: `ActivityLog` holds notes, logged calls/emails/meetings, tasks, stage changes and AI tool calls
  (agents and MCP). Entries on a deal or contact also carry the company id, so a company's timeline rolls everything up.
  System and AI entries can't be deleted because they are the audit trail.

## Demo data

The seed is deterministic C# (Bogus with a fixed seed and hand-written B2B copy). No LLM is involved. It creates
40 companies, 120 contacts, 60 deals spread across every pipeline stage, and roughly 280 timeline entries, including
open and overdue tasks for each seller. Dates are relative to today, so the demo always looks current.
Acme Corporation, Globex Industries and Initech are fixed anchor accounts used by the demo script. Their buyers are
the three customer-portal personas and the billing contacts on their subscriptions, so invoices and receipts land in
their Mailpit inboxes.

To restore the seed before a meeting, sign in as the admin and use **Reset demo data** on the home page, or call
`POST /api/admin/reset-demo`. This replaces companies, contacts, deals, activity, quotes, contracts and billing data in the demo tenant only. Users
and settings are kept. Set `Seed__AllowReset=false` to disable it.

The CPQ seed adds 15 products, two price books ("Standard" and a "Partner & non-profit" book at 80% of list), four
discount guardrails, two quote templates and 30 quotes covering every status. Three quotes wait in the Finance
approval inbox; one is the Globex anchor at 20% off. Deal amounts match their latest quote. The Acme "Pro seats
expansion" deal has no quote on purpose, because the demo creates one live.

## Quote-to-cash rules (CPQ)

- **Pricing** lives in the Domain (`PricingEngine`). Flat prices multiply by quantity. Volume tiers price every unit
  at the band the total quantity falls into. Graduated tiers price each unit in its own band. The builder's live
  totals come from `POST /api/quotes/{id}/preview`, so the browser never re-implements pricing.
- **Totals are first-year values.** Recurring lines are annualized (monthly × 12, quarterly × 4) and one-time lines
  count once. Each line snapshots its product and price, so later catalog edits never change a sent quote.
- **Guardrails** trigger when a value is strictly above the threshold. `Block` rules stop submit and send.
  `RequireApproval` rules create approval steps: lower steps first, and same-step rules for the same role merge into
  one approval. Approvers act only on their role's steps; admins can act on any. Rejecting requires a comment.
- **Workflow**: Draft → (Submit) → Pending approval → Approved → (Send) → Sent. A quote within guardrails can be sent
  directly. Sending creates an unguessable customer link, valid until the quote's valid-until date, and moves
  early-stage deals to Proposal. Revising creates the next version and supersedes the old one, which also revokes
  its link. The quote page can compare a version with the previous one.
- **Email** goes through SMTP. Locally, every message lands in Mailpit (http://localhost:8125). With
  `Email:Delivery=Outbox` (the hosted demo) nothing is sent: staff read every message on the **Outbox** page. Emails a person sends from
  the app (quotes, invoices) need an explicit click; the billing run emails new invoices and card receipts on its own.
- **Numbers** (`Q-1001`, …) come from an atomic per-tenant counter, a single upsert statement that is safe under
  concurrency.

## E-signature, contracts and renewals

- **Public quote page** (`/q/{token}`): the emailed link needs no login, because the 256-bit token is the
  credential. The link stops working after the quote's valid-until date (the API returns `410 Gone`) and when the
  quote is revised. After signing, the signer can still download the signed copy for 180 days. Public endpoints are
  rate-limited per IP.
- **Demo e-signature**: the customer types or draws a signature and confirms a consent statement. OpenRevenue records
  the name, email, IP address (from `X-Forwarded-For`, behind our nginx), browser, timestamp and the SHA-256 of the
  exact quote PDF they accepted. It then produces a signed PDF with a signature certificate page. This is clearly
  labelled as a demo, not a certified e-signature provider.
- **On signing**: the quote becomes Accepted, the deal becomes Closed won (with the amount set to the quote total),
  and a contract (`C-####`) starts that day for 12 months with auto-renewal and a 30-day notice period. The owner and
  the signer get emails.
- **Renewals**: a daily Hangfire job (`Jobs__ContractRenewalsCron`, 07:00 UTC by default) creates a task and an email
  for the owner 90, 60 and 30 days before each contract's end date, once per window. It also rolls auto-renewing
  contracts into their next term and expires the rest. Admins can run it on demand from **Contracts → Run renewal
  check**. The Hangfire dashboard is at http://localhost:5180/hangfire (enabled in docker compose; the API port is
  bound to localhost).
- **Seed**: 18 contracts: one per won deal, plus 4 prior-year terms marked Renewed. Deals won through an accepted
  quote carry a full e-signature with a signed PDF.

## Billing, payments and the customer portal

- **Subscriptions** (`S-####`) start automatically when a quote is signed, from its lines. The billing cycle follows
  the largest recurring line, and prices are converted to that cycle. The subscription is billed from the contract
  start date, so the next billing run issues the first invoice (including one-time fees).
- **Billing run**: a daily Hangfire job (`Jobs__BillingCron`, 06:00 UTC by default) bills every subscription whose
  next billing date has arrived, **in advance** for the coming period. It catches up on missed periods, ends
  subscriptions set to cancel at period end, applies open credit notes, and marks invoices past their due date as
  overdue. Finance and admins can run it on demand from **Invoices → Run billing**. Running it twice on the same day
  issues nothing new.
- **Invoices** (`INV-####`) carry tax from the **Tax rules** table (Catalog → Tax rules), chosen by the customer
  company's country and region; a region rule wins over a country rule, and rules can be tax-inclusive. The seeded
  rates (US 7.25% demo, UK 20%, DE 19%, CA 5%) are demo values, not tax advice. Invoices are emailed with a portal
  link and have a branded PDF. Finance can record manual payments (partial or full), issue credit notes, void unpaid
  invoices and create card payment links.
- **Mid-term changes**: changing a seat quantity shows a proration preview first. Upgrades are charged straight away
  on a proration invoice for the remaining days of the period (with tax). Downgrades become a credit note applied to
  the next invoice. **Cancel** stops renewal at the end of the paid period and can be undone until then.
- **Card payments are test mode only.** Without Stripe keys, payment links open OpenRevenue's built-in test checkout
  (`/pay/{token}`), which accepts only Stripe's documented test cards: `4242 4242 4242 4242` succeeds and
  `4000 0000 0000 0002` is declined. Nothing is charged and card numbers are never stored. A payment is recorded
  exactly once, however many times it is reported.
- **Customer portal** (`/portal`): customers see their balance, invoices (with PDF download and **Pay**),
  subscriptions and quotes, scoped to their own company by the API. They sign in with a password or a **magic link**
  (`/portal/sign-in`) that works once and expires after 15 minutes; requesting one never reveals whether an email
  has an account.
- **Live updates**: a SignalR hub (`/hubs/notifications`) pushes invoice and payment events. Staff screens refresh and
  show a toast when a customer pays; customers only receive events for their own company.
- **Seed**: 18 subscriptions (14 active across monthly, quarterly and annual billing, 4 churned), about 170 invoices
  produced by the real billing engine, payments with a realistic spread of late payers, 2 credit notes and 3
  mid-term changes.

### Using real Stripe test mode (optional)

1. Create a free Stripe account and stay in **test mode**. Copy the test secret key (`sk_test_…`).
2. Install the [Stripe CLI](https://docs.stripe.com/stripe-cli) and forward webhooks to the API:

   ```bash
   stripe login
   stripe listen --forward-to localhost:5180/api/webhooks/stripe
   ```

   The CLI prints a webhook signing secret (`whsec_…`).
3. Put both values in `.env` (never commit it) and restart the API:

   ```bash
   STRIPE_SECRET_KEY=sk_test_...
   STRIPE_WEBHOOK_SECRET=whsec_...
   docker compose up -d api
   ```

Payment links then open Stripe Checkout. The payment is recorded from the signed `checkout.session.completed`
webhook, or when the customer returns to the portal if the webhook hasn't arrived yet. Live keys (`sk_live_…`) are
refused: the API logs an error and keeps using the built-in test checkout. For local runs without Docker, use
`dotnet user-secrets set "Stripe:SecretKey" "sk_test_..."` instead.

## Revenue reporting

**Reports** (staff only) shows, for a date range (default: the last 12 calendar months) and optionally one rep and
one product:

| Figure | How it is calculated |
| --- | --- |
| Quoted | First-year value of quotes **sent** in the range (superseded versions excluded) |
| Billed | Invoices issued in the range, **excluding tax** (void and draft invoices excluded) |
| Collected | Payments received in the range, excluding the tax share of each invoice |
| MRR / ARR | Recurring subscription items per month, as of the range end (or today); ARR = MRR × 12. Past MRR undoes later seat changes |
| New / churned MRR, churn rate | MRR of subscriptions started / canceled in the range; churn rate = churned MRR ÷ MRR at the range start |
| Receivables aging | Unpaid balances (incl. tax) as of today, by days past due: 0–30, 31–60, 61–90, 90+ |
| DSO | Open receivables ÷ invoiced in the trailing 90 days × 90 |
| Pipeline by stage, win rate | Open deals now; won ÷ (won + lost) for deals closed in the range, per rep |
| Top customers, revenue by product | Billed and collected in the range, open receivables and current MRR |

- **Rep** means the deal owner (pipeline, win rate), the quote owner (quoted) and the subscription owner, falling
  back to the account owner (billing, MRR, receivables). The **product** filter applies to revenue and MRR, not to
  pipeline, win rate or receivables.
- Only documents in the workspace currency are included; nothing is converted.
- Every card has a **table view** and a **CSV** download (`GET /api/reports/{kind}/csv`, UTF-8 with BOM, values
  that would run as spreadsheet formulas are neutralised). The same report functions (`GET /api/reports/{kind}`)
  are the fixed set the Phase 7 Data Q&A agent will call — it never writes SQL.
- The page refreshes itself when invoices are issued or paid (SignalR), so a customer payment shows up as collected
  revenue without a reload.

## AI layer

All AI runs against **one Azure OpenAI deployment pair** (a mini chat model and a small embeddings model, names set in
config) or the free **Mock** (the default in Development and docker compose). Every model call goes through
**`AiCostGuard`**:

- **Hard caps.** Before each call the guard reserves its worst-case cost (prompt + `max_output_tokens` at the
  configured per-model rates) and refuses the call if it could take spend past the **daily cap ($0.75)** or the
  **total cap ($8.00)**. Users see "AI budget reached"; everything that isn't AI keeps working.
- **Every call is priced and recorded** in the `ai_usage` table (agent, model, input/output tokens, USD, cached).
  Rates per model live in `appsettings.json` (`AI:Rates`); a model without a rate is refused at startup in Azure mode.
- **`max_output_tokens`** (default 600) is set on every call, and tool loops are limited to 4 rounds per message.
- **Identical prompts are cached for 24 hours** in Postgres (`ai_cache`), keyed by workspace, model, messages, tools
  and options. Cache hits cost nothing.
- Admins see **"AI spend: $x.xx / $8.00"** in the header; resetting demo data never resets spend.

Every agent is a system prompt plus **typed tools that call Application services**, so tenant and role checks are the
same as everywhere else. The model never sees SQL. **Every tool call is logged to the activity log** (kind
`AiAction`), and every AI-generated outbound action (a quote, an email, a payment link) is only a proposal until a
person clicks to confirm it. Chats stream over server-sent events and show which tools were used.

| Agent | Where | What it does |
| --- | --- | --- |
| Quote Copilot | **Ask AI** in the header, or **Ask Copilot** on a deal | Finds the deal, prices a draft quote with the real pricing engine and guardrails, summarises deal history, drafts cover emails. "Create draft quote" and "Send with this note" are separate, confirmed steps. |
| Closing Agent | Public quote page ("Questions? Ask us") | Answers only from the quote and the published FAQ/terms (**Catalog → Knowledge base**), retrieved by similarity search over pgvector embeddings. It escalates pricing requests and unanswerable questions to the rep (task + email). |
| Billing Agent | Customer portal ("Billing assistant") | What do I owe, list invoices, offer a card payment or an invoice email. Read-only: the customer confirms each action. |
| Collections Agent | **Collections** (Finance, admins); daily at 06:30 UTC or **Draft reminders now** | Ranks overdue invoices by amount × days overdue × payment risk, drafts reminders whose tone escalates (friendly → firm → final) and queues them for approval. Approved emails get a fresh payment link. |
| Renewal & expansion signals | Home and company pages; nightly at 02:00 UTC | Flags renewals within 90 days, seat growth and payment issues, with a one-paragraph brief and a suggested next action. |
| Data Q&A | **Ask AI → Data Q&A** | Picks one of the fixed report functions (the same ones as Reports and CSV export) and answers with a table plus chart. |

**Mock mode** is deterministic C#: it reads the request with simple rules, makes the same tool calls a model would
(so authorisation, logging, proposals and charts run for real) and writes the reply from the tool results. Replies
start with "(mock)". Mock embeddings are hashed word features, so retrieval works offline too. To use Azure OpenAI,
set `AI_MODE=Azure`, the endpoint, key, both deployment names and their model names in `.env` — step by step in
[`docs/AZURE_OPENAI.md`](docs/AZURE_OPENAI.md). What a demo costs (cents) is in [`docs/COSTS.md`](docs/COSTS.md).

## Integrations

**Integrations** in the staff app (Admin; Finance can export):

- **Accounting** — `IAccountingSync` has a CSV implementation that exports a double-entry journal (invoices with
  revenue and tax lines, payments, credit notes; each document balances to zero) that QuickBooks, Xero and most
  ledgers can import. QuickBooks Online and Xero are stubs behind the same interface, ready for an OAuth connector.
  `GET /api/integrations/accounting/csv/export?from=…&to=…`.
- **Outbound webhooks** — `quote.sent`, `quote.accepted`, `invoice.issued`, `payment.received`, `invoice.paid`.
  Each endpoint gets its own secret (shown once, stored encrypted with Data Protection). Requests carry
  `OpenRevenue-Event`, `OpenRevenue-Delivery` and `OpenRevenue-Signature: t=<unix>,v1=<hex>` where `v1` is
  HMAC-SHA256 of `"<t>.<raw body>"`. Deliveries retry after 1 min, 5 min, 30 min and 2 h (5 attempts). Targets must
  use https and resolve to public addresses (no loopback, private, link-local or metadata IPs; redirects aren't
  followed). For local testing only, `Integrations__WebhooksAllowHttp` / `Integrations__WebhooksAllowPrivateNetworks`
  relax this.
- **MCP server** — `POST /mcp` (Streamable HTTP, stateless) exposes read-only tools `search_deals`,
  `get_invoice_status` and `ar_summary` to external AI clients. It requires a staff bearer token, goes through the
  same handlers (tenant and role rules apply) and logs every call. Disable with `Integrations__McpEnabled=false`.
  Example client configuration:

  ```json
  { "servers": { "openrevenue": { "type": "http", "url": "http://localhost:5173/mcp",
      "headers": { "Authorization": "Bearer <token from POST /api/auth/login>" } } } }
  ```

## Testing

| Suite | What it covers | Run |
| --- | --- | --- |
| Unit (`tests/OpenRevenue.UnitTests`) | pricing tiers, guardrails, signatures, proration, tax, billing periods, report maths, CSV safety, AI cost math, collections ranking, mock agents, SSRF guard, webhook signing | `dotnet test src/backend/tests/OpenRevenue.UnitTests` |
| Integration (`tests/OpenRevenue.Api.Tests`) | every API area end to end against Postgres in Testcontainers: tenancy isolation, CRM, CPQ workflow, e-signature, billing runs, payments and Stripe webhook verification, portal isolation, reports, all six agents, the cost guard (caps, cache, output limit), RAG, collections, webhooks, accounting export, MCP | `dotnet test src/backend` (needs Docker); set `OPENREVENUE_TEST_DB=SqlServer` to run the same suite on SQL Server 2025 |
| End to end (`e2e/`) | three golden paths in a real browser against the compose stack: Copilot quote → approval → send → Closing Agent → sign; billing run → Billing Agent → test-card payment; collections approval → Mailpit, Data Q&A chart, spend badge | `cd e2e && npm ci && npx playwright install chromium && npx playwright test` (stack running) |

CI runs all three on every push (GitHub Actions; the E2E job starts the stack in Mock mode, so it needs no secrets),
runs the integration suite a second time on SQL Server 2025, and publishes the API image to GHCR.

## Local development without Docker for the apps

```bash
docker compose up -d postgres mailpit          # infrastructure only
dotnet run --project src/backend/src/OpenRevenue.Api   # API on http://localhost:5180
cd src/web && npm install && npm run dev       # SPA on http://localhost:5173 (proxies /api)
```

Secrets for local runs go in user-secrets, never in `appsettings*.json`:

```bash
cd src/backend/src/OpenRevenue.Api
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)"
dotnet user-secrets set "AI:ApiKey" "<azure-openai-key>"
```

Useful commands:

| Task | Command |
| --- | --- |
| Backend tests (needs Docker) | `dotnet test src/backend` |
| Regenerate the typed API client | `cd src/web && npm run gen:api` |
| Add an EF migration | `dotnet ef migrations add <Name> -p src/backend/src/OpenRevenue.Infrastructure -s src/backend/src/OpenRevenue.Api -o Persistence/Migrations` |
| …and its SQL Server twin | `dotnet ef migrations add <Name> -p src/backend/src/OpenRevenue.Migrations.SqlServer -s src/backend/src/OpenRevenue.Migrations.SqlServer -o Migrations` |
| Lint + build the web app | `cd src/web && npm run lint && npm run build` |

`dotnet ef` is pinned as a local tool. Run `dotnet tool restore` once.

## Delivery status

| Phase | Scope | Status |
| --- | --- | --- |
| 1 | Scaffold, docker compose, auth (Identity + JWT), tenants, CI | ✅ |
| 2 | CRM core: companies, contacts, Kanban deal pipeline, timeline with notes/tasks, full-text search, seed + reset | ✅ |
| 3 | Catalog (tiered pricing), CPQ quote builder, guardrails + multi-step approvals, versioning + diff, PDF, email | ✅ |
| 4 | Public quote page, demo e-signature + signed PDF certificate, contracts, renewal calendar + Hangfire alerts | ✅ |
| 5 | Subscriptions + proration, daily billing run, invoices + tax, Stripe test payments, customer portal, live updates | ✅ |
| 6 | Revenue reporting dashboard: quoted/billed/collected, MRR/ARR, churn, AR aging, DSO, pipeline, win rate, top customers, CSV | ✅ |
| 7 | AI layer: `AiCostGuard` spend caps + cache, Mock mode, six agents, RAG knowledge base, semantic note search, spend badge | ✅ |
| 8 | Integrations (accounting CSV, signed webhooks, MCP), Playwright golden paths, docs, demo script, Bicep | ✅ |
| + | Azure SQL provider, email Outbox, free-tier Azure hosting (SQL free offer, Container Apps, Static Web Apps) | ✅ |

## License

[MIT](LICENSE)
