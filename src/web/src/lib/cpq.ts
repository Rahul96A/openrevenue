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

export const contractNumber = (number: number) => `C-${number}`

export const CONTRACT_STATUS_META: Record<'Active' | 'Expired' | 'Terminated' | 'Renewed', { label: string; tone: 'success' | 'neutral' | 'danger' | 'primary' }> = {
  Active: { label: 'Active', tone: 'success' },
  Expired: { label: 'Expired', tone: 'neutral' },
  Terminated: { label: 'Terminated', tone: 'danger' },
  Renewed: { label: 'Renewed', tone: 'primary' },
}

export const RENEWAL_LABEL: Record<'AutoRenew' | 'Manual' | 'None', string> = {
  AutoRenew: 'Auto-renews',
  Manual: 'Manual renewal',
  None: 'Ends at term',
}

/** Urgency of an upcoming renewal: the 30/60/90-day alert windows. */
export function renewalTone(daysUntilEnd: number): 'danger' | 'warning' | 'accent' | 'neutral' {
  return daysUntilEnd <= 30 ? 'danger' : daysUntilEnd <= 60 ? 'warning' : daysUntilEnd <= 90 ? 'accent' : 'neutral'
}
