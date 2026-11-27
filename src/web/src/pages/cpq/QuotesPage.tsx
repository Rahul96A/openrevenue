import { useEffect, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { FileText, Search } from 'lucide-react'
import { useListQuotes } from '@/api/generated/endpoints/quotes/quotes'
import type { QuoteStatus } from '@/api/generated/model'
import { OwnerSelect } from '@/components/crm/pickers'
import { QuoteStatusBadge } from '@/components/cpq/QuoteStatusBadge'
import { PageHeader, Pagination, Select } from '@/components/ui/form'
import { Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { QUOTE_STATUS_META, QUOTE_STATUSES, quoteLabel } from '@/lib/cpq'
import { formatDate, formatMoney } from '@/lib/format'
import { useDebounced } from '@/lib/hooks'

export interface QuotesSearch {
  search?: string
  status?: QuoteStatus
  owner?: string
  page?: number
}

export function QuotesPage({ search, onSearchChange }: { search: QuotesSearch; onSearchChange: (next: QuotesSearch) => void }) {
  const navigate = useNavigate()
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined, page: undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const query = useListQuotes(
    { search: search.search, status: search.status, ownerId: search.owner, page: search.page ?? 1, pageSize: 20 },
    { query: { placeholderData: (previous) => previous } },
  )

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader title="Quotes" description="Every quote across your pipeline. Create new quotes from a deal." />

      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter quotes" placeholder="Quote number, title or company" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <Select
          aria-label="Status"
          className="sm:w-52"
          value={search.status ?? ''}
          onChange={(e) => onSearchChange({ ...search, status: (e.target.value || undefined) as QuoteStatus | undefined, page: undefined })}
        >
          <option value="">All statuses</option>
          {QUOTE_STATUSES.filter((s) => s !== 'Superseded').map((s) => (
            <option key={s} value={s}>
              {QUOTE_STATUS_META[s].label}
            </option>
          ))}
        </Select>
        <OwnerSelect aria-label="Owner" placeholder="All owners" className="sm:w-48" value={search.owner ?? ''} onChange={(e) => onSearchChange({ ...search, owner: e.target.value || undefined, page: undefined })} />
      </div>

      {query.isError ? (
        <ErrorState message="Could not load quotes." onRetry={() => void query.refetch()} />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Quote</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium md:table-cell">Company</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Status</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">Total (yr 1)</th>
                  <th scope="col" className="hidden whitespace-nowrap px-4 py-2.5 font-medium lg:table-cell">Valid until</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium xl:table-cell">Owner</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {query.isPending
                  ? Array.from({ length: 8 }, (_, i) => (
                      <tr key={i}>
                        <td colSpan={6} className="px-4 py-3">
                          <Skeleton className="h-5 w-full" />
                        </td>
                      </tr>
                    ))
                  : query.data.items.map((q) => (
                      <tr key={q.id} className="cursor-pointer hover:bg-muted/40" onClick={() => void navigate({ to: '/quotes/$quoteId', params: { quoteId: q.id } })}>
                        <td className="px-4 py-3">
                          <Link to="/quotes/$quoteId" params={{ quoteId: q.id }} className="font-medium hover:underline" onClick={(e) => e.stopPropagation()}>
                            {q.title}
                          </Link>
                          <p className="font-mono text-xs text-muted-foreground">{quoteLabel(q.number, q.version)}</p>
                        </td>
                        <td className="hidden px-4 py-3 md:table-cell">{q.companyName}</td>
                        <td className="px-4 py-3">
                          <QuoteStatusBadge status={q.status} />
                        </td>
                        <td className="whitespace-nowrap px-4 py-3 text-right font-medium tabular-nums">
                          {formatMoney(q.total, q.currency)}
                          {q.maxDiscountPercent > 0 && <span className="block text-xs font-normal text-muted-foreground">up to {q.maxDiscountPercent}% off</span>}
                        </td>
                        <td className="hidden whitespace-nowrap px-4 py-3 text-muted-foreground lg:table-cell">{formatDate(q.validUntil)}</td>
                        <td className="hidden whitespace-nowrap px-4 py-3 xl:table-cell">{q.ownerName ?? '—'}</td>
                      </tr>
                    ))}
              </tbody>
            </table>
          </div>
          {!query.isPending && query.data.items.length === 0 && (
            <div className="p-6">
              <EmptyState icon={<FileText />} title="No quotes match" description="Try another status or search. New quotes start from a deal." />
            </div>
          )}
        </Card>
      )}

      {query.data && (
        <Pagination page={query.data.page} totalPages={query.data.totalPages ?? 1} totalCount={query.data.totalCount} label={['quote', 'quotes']} onPageChange={(page) => onSearchChange({ ...search, page })} />
      )}
    </div>
  )
}
