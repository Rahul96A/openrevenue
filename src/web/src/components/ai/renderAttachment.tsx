import type { ChatAttachment } from '@/lib/ai'
import { EmailDraftCard, EmailInvoiceCard, EscalationCard, PaymentProposalCard, QuoteProposalCard, ReportAnswerCard } from './Attachments'

/** Renders any attachment kind; unknown kinds are ignored. */
export function renderAgentAttachment(attachment: ChatAttachment, options: { canSaveQuotes?: boolean } = {}) {
  const p = attachment.payload as never
  switch (attachment.kind) {
    case 'quoteProposal':
      return <QuoteProposalCard proposal={p} canSave={options.canSaveQuotes ?? false} />
    case 'emailDraft':
      return <EmailDraftCard draft={p} />
    case 'report':
      return <ReportAnswerCard answer={p} />
    case 'escalation':
      return <EscalationCard repName={(attachment.payload as { repName: string }).repName} />
    case 'paymentProposal':
      return <PaymentProposalCard proposal={p} />
    case 'emailInvoiceProposal':
      return <EmailInvoiceCard proposal={p} />
    default:
      return null
  }
}
