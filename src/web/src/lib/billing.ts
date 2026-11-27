import type {
  BillingCycle,
  CreditNoteStatus,
  InvoiceLineKind,
  InvoiceStatus,
  PaymentMethod,
  PaymentProvider,
  SubscriptionChangeKind,
  SubscriptionStatus,
} from '@/api/generated/model'

type Tone = 'neutral' | 'primary' | 'accent' | 'success' | 'warning' | 'danger'

export const INVOICE_STATUS_META: Record<InvoiceStatus, { label: string; tone: Tone }> = {
  Draft: { label: 'Draft', tone: 'neutral' },
  Open: { label: 'Open', tone: 'primary' },
  PartiallyPaid: { label: 'Partially paid', tone: 'accent' },
  Paid: { label: 'Paid', tone: 'success' },
  Overdue: { label: 'Overdue', tone: 'danger' },
  Void: { label: 'Void', tone: 'neutral' },
}
export const INVOICE_STATUSES = Object.keys(INVOICE_STATUS_META) as InvoiceStatus[]

export const SUBSCRIPTION_STATUS_META: Record<SubscriptionStatus, { label: string; tone: Tone }> = {
  Active: { label: 'Active', tone: 'success' },
  Canceling: { label: 'Cancels at period end', tone: 'warning' },
  Canceled: { label: 'Canceled', tone: 'neutral' },
}
export const SUBSCRIPTION_STATUSES = Object.keys(SUBSCRIPTION_STATUS_META) as SubscriptionStatus[]

export const CYCLE_LABEL: Record<BillingCycle, string> = { Monthly: 'Monthly', Quarterly: 'Quarterly', Annual: 'Annual' }
export const CYCLE_UNIT: Record<BillingCycle, string> = { Monthly: 'month', Quarterly: 'quarter', Annual: 'year' }

export const PAYMENT_METHOD_LABEL: Record<PaymentMethod, string> = {
  Card: 'Card',
  BankTransfer: 'Bank transfer',
  Ach: 'ACH',
  Check: 'Check',
  Other: 'Other',
}

export const PROVIDER_LABEL: Record<PaymentProvider, string> = {
  Manual: 'Recorded manually',
  Stripe: 'Stripe (test mode)',
  Simulated: 'Test checkout',
}

export const LINE_KIND_LABEL: Record<InvoiceLineKind, string> = {
  Recurring: 'Subscription',
  OneTime: 'One-time',
  Proration: 'Proration',
  Adjustment: 'Adjustment',
}

export const CREDIT_STATUS_LABEL: Record<CreditNoteStatus, string> = { Open: 'Open', Applied: 'Applied', Void: 'Void' }

export const CHANGE_KIND_LABEL: Record<SubscriptionChangeKind, string> = {
  Created: 'Started',
  QuantityChange: 'Quantity change',
  CancelScheduled: 'Cancellation scheduled',
  Reactivated: 'Reactivated',
  Canceled: 'Canceled',
}

export const invoiceNumber = (number: number) => `INV-${number}`
export const subscriptionNumber = (number: number) => `S-${number}`
export const creditNoteNumber = (number: number) => `CN-${number}`

/** Money with cents (invoices are exact; dashboards round). */
export function formatAmount(amount: number, currency = 'USD') {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency, minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(amount)
}

/** Stripe's documented test cards — the built-in checkout accepts nothing else. */
export const TEST_CARDS = {
  success: '4242 4242 4242 4242',
  declined: '4000 0000 0000 0002',
}
