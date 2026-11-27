import type { BillingPeriod, PricingModel, ProductType, QuoteStatus } from '@/api/generated/model'

type Tone = 'neutral' | 'primary' | 'accent' | 'success' | 'warning' | 'danger'

export const QUOTE_STATUS_META: Record<QuoteStatus, { label: string; tone: Tone; description: string }> = {
  Draft: { label: 'Draft', tone: 'neutral', description: 'Being prepared' },
  PendingApproval: { label: 'Pending approval', tone: 'warning', description: 'Waiting on an approver' },
  Approved: { label: 'Approved', tone: 'primary', description: 'Ready to send' },
  Rejected: { label: 'Rejected', tone: 'danger', description: 'Needs changes before resubmitting' },
  Sent: { label: 'Sent', tone: 'accent', description: 'Shared with the customer' },
  Accepted: { label: 'Accepted', tone: 'success', description: 'Signed by the customer' },
  Declined: { label: 'Declined', tone: 'danger', description: 'Declined by the customer' },
  Expired: { label: 'Expired', tone: 'neutral', description: 'Past its valid-until date' },
  Superseded: { label: 'Superseded', tone: 'neutral', description: 'Replaced by a newer version' },
}

export const QUOTE_STATUSES = Object.keys(QUOTE_STATUS_META) as QuoteStatus[]

export const PERIOD_LABEL: Record<NonNullable<BillingPeriod>, string> = { Monthly: 'month', Quarterly: 'quarter', Annual: 'year' }

export function cadence(type: ProductType, period: BillingPeriod | null | undefined) {
  return type === 'OneTime' ? 'one-time' : `per ${PERIOD_LABEL[period ?? 'Annual']}`
}

export const PRICING_MODEL_LABEL: Record<PricingModel, string> = {
  Flat: 'Flat',
  Volume: 'Volume tiers',
  Graduated: 'Graduated tiers',
}

export const PRICING_MODEL_HELP: Record<PricingModel, string> = {
  Flat: 'One price per unit regardless of quantity.',
  Volume: 'The band the total quantity falls into sets the price for every unit.',
  Graduated: 'Each unit is priced by the band it falls into (stair-step).',
}

/** "Q-1007" */
export const quoteNumber = (number: number) => `Q-${number}`

/** Display a quote number + version, e.g. "Q-1007 · v2". */
export const quoteLabel = (number: number, version: number) => (version > 1 ? `${quoteNumber(number)} · v${version}` : quoteNumber(number))
