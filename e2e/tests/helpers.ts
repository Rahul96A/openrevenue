import { expect, type APIRequestContext, type Page } from '@playwright/test'

export const PASSWORD = 'Demo123!'
export const USERS = {
  admin: 'admin@northwind.test',
  rep: 'jordan.lee@northwind.test', // owns the Acme "Pro seats expansion" deal
  finance: 'finance@northwind.test',
  customer: 'buyer@acme.test',
} as const

export const MAILPIT_URL = process.env.MAILPIT_URL ?? 'http://localhost:8125'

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
  const response = await request.post('/api/auth/login', { data: { email, password: PASSWORD } })
  expect(response.ok()).toBeTruthy()
  return ((await response.json()) as { accessToken: string }).accessToken
}

export async function apiGet<T>(request: APIRequestContext, token: string, url: string): Promise<T> {
  const response = await request.get(url, { headers: { Authorization: `Bearer ${token}` } })
  expect(response.ok(), `${url} → ${response.status()}`).toBeTruthy()
  return (await response.json()) as T
}

interface MailpitMessage {
  ID: string
  Subject: string
  To: { Address: string }[]
}

/** Waits for an email in Mailpit whose subject contains `subject`, and returns its plain-text body. */
export async function waitForEmail(request: APIRequestContext, subject: string, timeoutMs = 15_000): Promise<{ to: string; text: string }> {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    const search = await request.get(`${MAILPIT_URL}/api/v1/search?query=${encodeURIComponent(`subject:"${subject}"`)}&limit=1`)
    if (search.ok()) {
      const { messages } = (await search.json()) as { messages: MailpitMessage[] }
      if (messages.length > 0) {
        const message = await (await request.get(`${MAILPIT_URL}/api/v1/message/${messages[0].ID}`)).json()
        return { to: messages[0].To[0]?.Address ?? '', text: (message as { Text: string }).Text }
      }
    }
    await new Promise((r) => setTimeout(r, 500))
  }
  throw new Error(`No email with subject containing "${subject}" arrived in Mailpit`)
}
