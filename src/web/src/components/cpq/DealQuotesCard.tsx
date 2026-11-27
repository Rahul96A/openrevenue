import { useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { FileText, Plus } from 'lucide-react'
import { toast } from 'sonner'
import { createQuote, useListQuotes } from '@/api/generated/endpoints/quotes/quotes'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { quoteLabel, quoteNumber } from '@/lib/cpq'
import { formatDate, formatMoney } from '@/lib/format'
import { ROLES } from '@/lib/roles'
import { QuoteStatusBadge } from './QuoteStatusBadge'

/** Quotes for a deal, newest first, with "New quote" for sales users on open deals. */
export function DealQuotesCard({ dealId, dealClosed }: { dealId: string; dealClosed: boolean }) {
  const { hasRole } = useAuth()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const quotes = useListQuotes({ dealId, pageSize: 50 })
  const [creating, setCreating] = useState(false)
  const canCreate = hasRole(ROLES.Admin, ROLES.SalesRep) && !dealClosed

  const create = async () => {
    setCreating(true)
    try {
      const quote = await createQuote({ dealId, priceBookId: null, templateId: null, title: null })
      await invalidateApi(queryClient, '/api/quotes', '/api/activities')
      toast.success(`${quoteNumber(quote.summary.number)} created`)
      await navigate({ to: '/quotes/$quoteId', params: { quoteId: quote.summary.id } })
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setCreating(false)
    }
  }

  return (
    <Card>
      <CardHeader className="flex-row items-center justify-between">
        <CardTitle>Quotes</CardTitle>
        {canCreate && (
          <Button size="sm" variant="outline" onClick={() => void create()} loading={creating}>
            <Plus aria-hidden /> New quote
          </Button>
        )}
      </CardHeader>
      <CardContent>
        {quotes.isPending ? (
          <Skeleton className="h-16 w-full" />
        ) : quotes.isError ? (
          <ErrorState message="Could not load quotes." onRetry={() => void quotes.refetch()} />
        ) : quotes.data.items.length === 0 ? (
          <EmptyState icon={<FileText />} title="No quotes yet" description={canCreate ? 'Create a quote to price this deal.' : undefined} />
        ) : (
          <ul className="divide-y">
            {quotes.data.items.map((q) => (
              <li key={q.id} className="flex items-center justify-between gap-3 py-2.5">
                <div className="min-w-0">
                  <Link to="/quotes/$quoteId" params={{ quoteId: q.id }} className="block truncate text-sm font-medium hover:underline">
                    {quoteLabel(q.number, q.version)} — {q.title}
                  </Link>
                  <div className="mt-1 flex items-center gap-2 text-xs text-muted-foreground">
                    <QuoteStatusBadge status={q.status} />
                    <span>valid until {formatDate(q.validUntil)}</span>
                  </div>
                </div>
                <span className="text-sm font-medium tabular-nums">{formatMoney(q.total, q.currency)}</span>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  )
}
