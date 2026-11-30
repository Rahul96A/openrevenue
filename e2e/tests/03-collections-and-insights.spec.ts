import { expect, test } from '@playwright/test'
import { login, MOCK_AI, USERS, waitForEmail } from './helpers'

/**
 * Demo steps 5–7: the Collections Agent drafts dunning emails for approval → Finance approves one → it arrives in
 * Mailpit with a payment link; Data Q&A answers "MRR trend last 6 months" with a chart; the spend badge stays at $0 in Mock.
 */
test('Collections inbox → approve → Mailpit; Data Q&A chart; spend badge', async ({ page, request }) => {
  await login(page, USERS.finance)
  await page.goto('/collections')
  await page.getByRole('button', { name: 'Draft reminders now' }).click()
  await expect(page.getByText(/reminders? drafted for review/)).toBeVisible()

  const first = page.getByRole('listitem').filter({ hasText: 'Priority #1' })
  await expect(first.getByText('AI suggestion — review before sending.')).toBeVisible()
  const subject = await first.getByRole('textbox').first().inputValue()
  await first.getByRole('button', { name: 'Approve & send' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Send reminder' }).click()
  await expect(page.getByText(/Reminder sent to/)).toBeVisible()

  const email = await waitForEmail(request, subject)
  expect(email.text).toContain('/pay/')
  expect(email.text).not.toContain('{{payment_link}}')

  // Data Q&A picks a fixed report and returns a chart.
  await page.getByRole('button', { name: 'Ask AI' }).click()
  const assistant = page.getByRole('complementary', { name: 'AI assistant' })
  await assistant.getByRole('tab', { name: 'Data Q&A' }).click()
  await assistant.getByRole('button', { name: 'MRR trend last 6 months' }).click()
  if (MOCK_AI) await expect(assistant.getByText(/MRR went from/)).toBeVisible() // a real model words its insight freely
  await expect(assistant.getByRole('img', { name: /chart/ })).toBeVisible()

  // Admins see AI spend against the $8 cap ($0.00 in Mock mode).
  await login(page, USERS.admin)
  await expect(page.getByText(/AI spend: \$\d+\.\d{2} \/ \$8\.00/)).toBeVisible()
})
