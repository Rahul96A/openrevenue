# OpenRevenue demo script (under 10 minutes)

The whole quote-to-cash story: an AI-drafted quote, approval, e-signature, automatic contract and subscription,
billing, a card payment that updates the dashboard live, AI collections and an AI data question — with the AI spend
badge staying under $1 (at $0.00 in Mock mode).

## Before the meeting (2 minutes)

1. `docker compose up -d` and open http://localhost:5173. Optionally switch to Azure OpenAI
   ([AZURE_OPENAI.md](AZURE_OPENAI.md)); everything below also works in Mock mode, where replies start with "(mock)".
   **Hosted demo on Azure** ([AZURE_HOSTING.md](AZURE_HOSTING.md)): open the web URL a minute early (the API and
   database wake from idle), sign in with the generated demo password, and read **Outbox** wherever this script
   says Mailpit.
2. Sign in as **admin@northwind.test** (password `Demo123!` for every account) → **Home → Reset demo data**.
3. Open three browser windows (or one normal + two private windows) so the personas don't share a session:
   - **A — Jordan Lee (sales rep):** `jordan.lee@northwind.test`
   - **B — Morgan Patel (finance):** `finance@northwind.test`
   - **C — customer**: used for the public quote link and **buyer@acme.test** (portal)
4. Open Mailpit in a tab: http://localhost:8125.

Talking points in *italics*; ⏱ shows a rough running time.

---

## 1. Quote Copilot drafts a quote, a 20% discount needs Finance approval ⏱ 0:00–2:00

**Window A (Jordan).**

1. Click **Ask AI** (top right). The Quote Copilot panel opens.
2. Type or click: **"Create a quote for Acme: 25 Pro seats annual, 20% discount, add onboarding"**.
3. Point out the **tool chips** (*deal search ✓, quote proposal ✓ — every tool call is logged on the deal's timeline*)
   and the **"AI suggestion — review before saving"** card: real catalog prices, $15,560 first-year value, and the
   warning *needs Finance approval — discounts above 15%*.
4. Click **Create draft quote** → the quote builder opens (*the AI never saves on its own; a person confirms*).
5. Click **Submit for approval**. The status becomes **Pending approval**.

**Window B (Morgan).**

6. **Approvals** (badge in the sidebar) → open the Acme quote → **Approve** → **Approve**.
   *Guardrails and multi-step approvals are rules, not prompts — the AI can't bypass them.*

## 2. Send the quote, ask the Closing Agent, sign ⏱ 2:00–4:00

**Window A.**

1. Refresh the quote → **Send to customer** → **Send email** (*human confirmation before anything leaves*).
2. In Mailpit open "Your quote Q-…" and click **View your quote** — or copy the link into **window C**.

**Window C (customer, not signed in).**

3. Click **Questions? Ask us** → **"Is our data encrypted at rest?"**. The answer cites the *Security and data
   protection* article (*retrieval over pgvector; it answers only from this quote and the published FAQ*).
4. Optional: **"Can you do a better price?"** → it **escalates** to the account manager (a task and an email to the rep)
   instead of negotiating.
5. Close the chat, tick the consent box, **Accept and sign** → **Accepted — thank you!**
   *Typed or drawn signature, with IP, browser, timestamp and the SHA-256 of the exact PDF on a certificate page.*

## 3. Contract and subscription are created automatically; run billing; the invoice appears ⏱ 4:00–5:00

**Window B (Morgan).**

1. **Contracts** → the new Acme contract (12 months, auto-renew) with its signature evidence.
2. **Subscriptions** → the new subscription, billed from today.
3. **Invoices → Run billing** → *"1 invoice issued"*. Open it: lines, tax (7.25% US demo rate), due in 30 days.
   The invoice email is in Mailpit.

## 4. Customer portal, Billing Agent, pay with 4242 — the dashboard updates live ⏱ 5:00–7:00

**Window B:** open **Reports** and leave it visible (*it refreshes itself over SignalR*).

**Window C:** sign in as **buyer@acme.test** (or use **Email me a sign-in link** on the login page and open it from
Mailpit — passwordless, single use, 15 minutes).

1. The portal shows the balance due. Click **Billing assistant** → **"What do I owe?"**.
2. Type **"Pay it"** → the assistant offers a **Pay $…** button (*AI suggestion — review before paying; read-only
   until you confirm*). Click it.
3. On the checkout page click **4242 4242 4242 4242**, then **Pay**. → **Payment received**.
   *Stripe test mode is used when `sk_test_` keys are configured; otherwise this built-in test checkout accepts only
   Stripe's documented test cards. Live keys are refused.*
4. **Window B:** a **Payment received** toast appears and **Collected** on Reports goes up without a reload.

## 5. Collections inbox: AI-drafted dunning emails, approve one, see it in Mailpit ⏱ 7:00–8:30

**Window B.**

1. **Collections** → **Draft reminders now** (the same job runs daily at 06:30 UTC).
2. Walk through **Priority #1**: *ranked by amount × days overdue × payment risk*; the reasoning line; tone escalates
   from friendly to firm to final.
3. Edit a word in the message if you like, then **Approve & send** → **Send reminder**.
4. Mailpit: the reminder arrived and `{{payment_link}}` became a real, secure payment link.

## 6. Data Q&A: "MRR trend last 6 months" → chart ⏱ 8:30–9:15

**Window B:** **Ask AI → Data Q&A** → **"MRR trend last 6 months"** → a line chart and a one-line insight.
*The model only picks one of the fixed report functions behind Reports and CSV export — it never writes SQL.*
Try **"What was collected in Q3 by product?"** for a bar chart.

## 7. The AI spend badge ⏱ 9:15–9:45

**Window A or any admin:** the header shows **AI spend: $0.0x / $8.00** (exactly $0.00 in Mock mode). Hover for
today's spend, number of calls and cache hits. *Every call is capped, priced and logged; daily $0.75 and total $8
caps are enforced before a call is made.*

---

## If something goes sideways

| Situation | Recovery |
| --- | --- |
| A step was already done in rehearsal | **Home → Reset demo data** (admin) restores the seed in seconds; spend history is kept. |
| "AI budget reached" | The cap did its job. Switch `AI_MODE=Mock` and `docker compose up -d api`, or raise the cap deliberately. |
| Collections inbox is empty | Click **Draft reminders now**; all overdue invoices may have been reminded in the last 7 days — reset demo data. |
| The live toast didn't appear | Reports still shows the new figure after a refresh; SignalR reconnects automatically. |
| No email in Mailpit | Check http://localhost:8125 is the Mailpit from this stack (`MAILPIT_PORT` in `.env`). |

The same journey runs automatically as three Playwright tests: `cd e2e && npx playwright test`.
