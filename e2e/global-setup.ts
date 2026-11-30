import { request, type FullConfig } from '@playwright/test'
import { API_URL, PASSWORD } from './tests/helpers'

/** Puts the demo workspace back to its seeded state before the golden paths run. */
export default async function globalSetup(config: FullConfig) {
  void config
  // Generous timeout: a scaled-to-zero hosted API (and its paused database) can take a minute to wake up.
  const api = await request.newContext({ baseURL: API_URL, timeout: 180_000 })
  const login = await api.post('/api/auth/login', { data: { email: 'admin@northwind.test', password: PASSWORD } })
  if (!login.ok()) throw new Error(`Cannot sign in to ${API_URL} — is the stack running (docker compose up)? ${login.status()}`)
  const { accessToken } = (await login.json()) as { accessToken: string }
  const reset = await api.post('/api/admin/reset-demo', { headers: { Authorization: `Bearer ${accessToken}` } })
  if (!reset.ok()) throw new Error(`Demo reset failed: ${reset.status()} ${await reset.text()}`)
  await api.dispose()
}
