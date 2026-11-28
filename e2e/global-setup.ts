import { request, type FullConfig } from '@playwright/test'

/** Puts the demo workspace back to its seeded state before the golden paths run. */
export default async function globalSetup(config: FullConfig) {
  const baseURL = config.projects[0].use.baseURL ?? 'http://localhost:5173'
  const api = await request.newContext({ baseURL })
  const login = await api.post('/api/auth/login', { data: { email: 'admin@northwind.test', password: 'Demo123!' } })
  if (!login.ok()) throw new Error(`Cannot sign in to ${baseURL} — is the stack running (docker compose up)? ${login.status()}`)
  const { accessToken } = (await login.json()) as { accessToken: string }
  const reset = await api.post('/api/admin/reset-demo', { headers: { Authorization: `Bearer ${accessToken}` } })
  if (!reset.ok()) throw new Error(`Demo reset failed: ${reset.status()} ${await reset.text()}`)
  await api.dispose()
}
