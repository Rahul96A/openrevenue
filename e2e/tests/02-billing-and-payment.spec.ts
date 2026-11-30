import { expect, test } from '@playwright/test'
import { login, MOCK_AI, USERS } from './helpers'

/**
 * Demo steps 3–4: Finance runs the billing job; the customer asks the Billing Agent what they owe, confirms the
 * proposed card payment and pays in the test checkout with 4242 4242 4242 4242.
 */
test('Billing run → Billing Agent → pay with the test card', async ({ page, browser }) => {
  // Finance runs today's billing (idempotent: re-running issues nothing twice).
  await login(page, USERS.finance)
  await page.goto('/invoices')
  await page.getByRole('button', { name: 'Run billing' }).click()
  await expect(page.getByText(/Billing run:/)).toBeVisible()

  // Customer portal.
  const customerContext = await browser.newContext()
  const customer = await customerContext.newPage()
  await login(customer, USERS.customer)
  await expect(customer).toHaveURL(/\/portal/)
  await expect(customer.getByText('Balance due')).toBeVisible()

  await customer.getByRole('button', { name: 'Billing assistant' }).click()
  const chat = customer.getByRole('dialog', { name: 'Billing assistant' })
  await chat.getByRole('button', { name: 'What do I owe?' }).click()
  // Mock wording is fixed; a real model words it freely but always shows the open invoices it looked up.
  await expect(chat.getByText(MOCK_AI ? /You owe/ : /INV-\d+/).first()).toBeVisible()

  await chat.getByRole('textbox').fill('Pay it')
  await expect(chat.getByRole('button', { name: 'Send' })).toBeEnabled() // previous reply finished streaming
  await chat.getByRole('textbox').press('Enter')
  // Mock proposes one payment; a real model may propose one per open invoice. Pay the first one it suggests.
  await expect(chat.getByText('AI suggestion — review before paying').first()).toBeVisible()
  const invoiceNumber = (await chat.getByText(/INV-\d+ · due/).first().textContent())!.match(/INV-\d+/)![0]
  await chat.getByRole('button', { name: /^Pay \$/ }).first().click()

  // Built-in test checkout (Stripe test mode is used instead when sk_test_ keys are configured).
  await expect(customer).toHaveURL(/\/pay\//)
  await customer.getByRole('button', { name: '4242 4242 4242 4242' }).click()
  await customer.getByRole('button', { name: /^Pay \$/ }).click()
  await expect(customer.getByText('Payment received')).toBeVisible()

  await customer.getByRole('link', { name: 'Back to your portal' }).click()
  await customer.getByRole('link', { name: 'Invoices', exact: true }).click()
  await expect(customer.getByRole('link', { name: new RegExp(`${invoiceNumber} Paid`) })).toBeVisible()
  await customerContext.close()

  // Finance sees the payment on the invoice list.
  await page.goto('/invoices?status=Paid')
  await expect(page.getByRole('cell', { name: 'Acme Corporation' }).first()).toBeVisible()
})
