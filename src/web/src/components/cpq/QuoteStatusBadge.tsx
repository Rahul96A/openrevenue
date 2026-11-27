import type { QuoteStatus } from '@/api/generated/model'
import { Badge } from '@/components/ui/primitives'
import { QUOTE_STATUS_META } from '@/lib/cpq'

export function QuoteStatusBadge({ status, className }: { status: QuoteStatus; className?: string }) {
  const meta = QUOTE_STATUS_META[status]
  return (
    <Badge tone={meta.tone} className={className} title={meta.description}>
      {meta.label}
    </Badge>
  )
}
