import { expect, test } from '@playwright/test'
import { apiGet, apiToken, login, USERS, waitForEmail } from './helpers'

/**
 * Demo steps 1–3: Quote Copilot drafts a quote from one sentence → 20% discount needs Finance approval → Finance
 * approves → the rep sends it → the customer asks the Closing Agent a question and signs → contract + subscription.
 */
test('Copilot quote → Finance approval → customer asks and signs', async ({ page, browser, request }) => {
  await login(page, USERS.rep)

  // 1. Quote Copilot proposes; nothing is saved until the rep confirms.
  await page.getByRole('button', { name: 'Ask AI' }).click()
  const assistant = page.getByRole('complementary', { name: 'AI assistant' })
  await assistant.getByRole('button', { name: /Create a quote for Acme/ }).click()
  await expect(assistant.getByText('AI suggestion — review before saving')).toBeVisible()
  await expect(assistant.getByText(/needs approval/i).first()).toBeVisible()
  await assistant.getByRole('button', { name: 'Create draft quote' }).click()
  await expect(page).toHaveURL(/\/quotes\/[0-9a-f-]{36}$/)
  const quoteId = page.url().split('/').pop()!
  await assistant.getByRole('button', { name: 'Close assistant' }).click()

  // The 20% discount triggers the Finance approval step.
  await page.getByRole('button', { name: 'Submit for approval' }).click()
  await expect(page.getByText('Pending approval').first()).toBeVisible()

  // 2. Finance approves in their own session.
  const financeContext = await browser.newContext()
  const finance = await financeContext.newPage()
  await login(finance, USERS.finance)
  await finance.goto(`/quotes/${quoteId}`)
  await finance.getByRole('button', { name: 'Approve' }).first().click()
  await finance.getByRole('dialog').getByRole('button', { name: 'Approve' }).click()
  await expect(finance.getByText('Approved').first()).toBeVisible()
  await financeContext.close()

  // 3. The rep sends it (with an explicit confirmation).
  await page.reload()
  await page.getByRole('button', { name: 'Send to customer' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Send email' }).click()
  await expect(page.getByText('Sent').first()).toBeVisible()
  const token = await apiToken(request, USERS.rep)
  const quote = await apiGet<{ publicUrl: string; summary: { number: number } }>(request, token, `/api/quotes/${quoteId}`)
  const sentEmail = await waitForEmail(request, `Your quote Q-${quote.summary.number}`)
  expect(sentEmail.text).toContain('/q/')

  // 4. The customer opens the link, asks the Closing Agent, and signs.
  const customerContext = await browser.newContext()
  const customer = await customerContext.newPage()
  await customer.goto(new URL(quote.publicUrl).pathname)
  await customer.getByRole('button', { name: 'Questions? Ask us' }).click()
  const chat = customer.getByRole('dialog', { name: 'Quote assistant' })
  await chat.getByRole('button', { name: 'Is our data encrypted at rest?' }).click()
  await expect(chat.getByText(/encrypted/i).first()).toBeVisible()
  await chat.getByRole('button', { name: 'Close assistant' }).click()

  await expect(customer.getByLabel('Full name')).not.toBeEmpty()
  await customer.getByRole('checkbox').check()
  await customer.getByRole('button', { name: 'Accept and sign' }).click()
  await expect(customer.getByText('Accepted — thank you!')).toBeVisible()
  await customerContext.close()

  // Contract and subscription were created automatically.
  const accepted = await apiGet<{ summary: { status: string }; acceptance: { contractNumber: number } }>(request, token, `/api/quotes/${quoteId}`)
  expect(accepted.summary.status).toBe('Accepted')
  expect(accepted.acceptance.contractNumber).toBeGreaterThan(1000)
})
