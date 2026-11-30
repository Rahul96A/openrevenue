import { expect, type APIRequestContext, type Page } from '@playwright/test'

/**
 * Targets (all optional; the defaults are the local docker compose stack in AI Mock mode):
 * - BASE_URL       web app (default http://localhost:5173)
 * - API_URL        API origin when it differs from the web app (hosted demo); default = BASE_URL
 * - E2E_PASSWORD   password of the demo accounts (hosted demo: generated); default Demo123!
 * - E2E_EMAIL      "mailpit" (default) or "outbox" (hosted demo: Email:Delivery=Outbox)
 * - E2E_AI         "mock" (default) or "azure": with a real model, assert the deterministic tool cards
 *                  rather than Mock-mode wording
 */
export const PASSWORD = process.env.E2E_PASSWORD ?? 'Demo123!'
export const BASE_URL = process.env.BASE_URL ?? 'http://localhost:5173'
export const API_URL = (process.env.API_URL ?? BASE_URL).replace(/\/$/, '')
export const EMAIL_SOURCE = process.env.E2E_EMAIL === 'outbox' ? 'outbox' : 'mailpit'
export const MOCK_AI = process.env.E2E_AI !== 'azure'

export const USERS = {
  admin: 'admin@northwind.test',
  rep: 'jordan.lee@northwind.test', // owns the Acme "Pro seats expansion" deal
  finance: 'finance@northwind.test',
  customer: 'buyer@acme.test',
} as const

export const MAILPIT_URL = process.env.MAILPIT_URL ?? 'http://localhost:8125'

/** Absolute API URL for request-context calls (works when the API lives on another origin). */
export const api = (path: string) => `${API_URL}${path}`

/** Signs in through the real login form. */
export async function login(page: Page, email: string) {
  // Sign out any previous user first (the login page redirects signed-in users away).
  await page.goto('/login')
  await page.evaluate(() => localStorage.removeItem('openrevenue.session'))
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).not.toHaveURL(/\/login/)
}

/** Bearer token for API checks (setup and assertions only; the flows themselves go through the UI). */
export async function apiToken(request: APIRequestContext, email: string) {
  const response = await request.post(api('/api/auth/login'), { data: { email, password: PASSWORD } })
  expect(response.ok()).toBeTruthy()
  return ((await response.json()) as { accessToken: string }).accessToken
}

export async function apiGet<T>(request: APIRequestContext, token: string, url: string): Promise<T> {
  const response = await request.get(api(url), { headers: { Authorization: `Bearer ${token}` } })
  expect(response.ok(), `${url} → ${response.status()}`).toBeTruthy()
  return (await response.json()) as T
}

interface MailpitMessage {
  ID: string
  Subject: string
  To: { Address: string }[]
}

interface OutboxSummary {
  id: string
  toEmail: string
  subject: string
}

/**
 * Waits for an email whose subject contains `subject` — in Mailpit locally, or in the app's Outbox on the hosted
 * demo — and returns its recipient and plain-text body.
 */
export async function waitForEmail(request: APIRequestContext, subject: string, timeoutMs = 20_000): Promise<{ to: string; text: string }> {
  const deadline = Date.now() + timeoutMs
  const token = EMAIL_SOURCE === 'outbox' ? await apiToken(request, USERS.admin) : ''
  while (Date.now() < deadline) {
    if (EMAIL_SOURCE === 'outbox') {
      const { emails } = await apiGet<{ emails: OutboxSummary[] }>(request, token, '/api/outbox')
      const match = emails.find((e) => e.subject.includes(subject))
      if (match) {
        const detail = await apiGet<{ toEmail: string; textBody: string }>(request, token, `/api/outbox/${match.id}`)
        return { to: detail.toEmail, text: detail.textBody }
      }
    } else {
      const search = await request.get(`${MAILPIT_URL}/api/v1/search?query=${encodeURIComponent(`subject:"${subject}"`)}&limit=1`)
      if (search.ok()) {
        const { messages } = (await search.json()) as { messages: MailpitMessage[] }
        if (messages.length > 0) {
          const message = await (await request.get(`${MAILPIT_URL}/api/v1/message/${messages[0].ID}`)).json()
          return { to: messages[0].To[0]?.Address ?? '', text: (message as { Text: string }).Text }
        }
      }
    }
    await new Promise((r) => setTimeout(r, 1000))
  }
  throw new Error(`No email with subject containing "${subject}" arrived (${EMAIL_SOURCE})`)
}
