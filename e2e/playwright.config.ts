import { defineConfig, devices } from '@playwright/test'

/**
 * Golden paths run against a running stack (`docker compose up`), in AI Mock mode by default.
 * BASE_URL defaults to the web container; MAILPIT_URL to Mailpit's UI/API port. For the hosted Azure demo, see the
 * environment switches in tests/helpers.ts (API_URL, E2E_PASSWORD, E2E_EMAIL=outbox, E2E_AI=azure).
 */
export default defineConfig({
  testDir: './tests',
  globalSetup: './global-setup.ts',
  fullyParallel: false,
  workers: 1, // the flows share one demo workspace
  retries: process.env.CI ? 1 : 0,
  timeout: process.env.E2E_AI === 'azure' ? 180_000 : 90_000, // real model calls are slower than Mock
  expect: { timeout: process.env.E2E_AI === 'azure' ? 45_000 : 15_000 },
  reporter: process.env.CI ? [['github'], ['html', { open: 'never' }]] : [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: process.env.BASE_URL ?? 'http://localhost:5173',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    viewport: { width: 1440, height: 900 },
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } }],
})
