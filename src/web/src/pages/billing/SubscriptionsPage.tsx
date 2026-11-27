import { useEffect, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { Repeat, Search } from 'lucide-react'
import { useListSubscriptions } from '@/api/generated/endpoints/subscriptions/subscriptions'
import type { SubscriptionStatus } from '@/api/generated/model'
import { PageHeader, Pagination, Select } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { CYCLE_LABEL, CYCLE_UNIT, formatAmount, SUBSCRIPTION_STATUS_META, subscriptionNumber } from '@/lib/billing'
import { formatDate } from '@/lib/format'
import { useDebounced } from '@/lib/hooks'

export interface SubscriptionsSearch {
  search?: string
  status?: SubscriptionStatus
  page?: number
}

export function SubscriptionsPage({ search, onSearchChange }: { search: SubscriptionsSearch; onSearchChange: (next: SubscriptionsSearch) => void }) {
  const navigate = useNavigate()
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined, page: undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const query = useListSubscriptions(
    { search: search.search, status: search.status, page: search.page ?? 1, pageSize: 25 },
    { query: { placeholderData: (previous) => previous } },
  )

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader title="Subscriptions" description="Created automatically when a customer signs a quote. Change quantities mid-term with automatic proration." />
      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter subscriptions" placeholder="Subscription number or company" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <Select aria-label="Status" className="sm:w-52" value={search.status ?? ''} onChange={(e) => onSearchChange({ ...search, status: (e.target.value || undefined) as SubscriptionStatus | undefined, page: undefined })}>
          <option value="">All statuses</option>
          {Object.entries(SUBSCRIPTION_STATUS_META).map(([value, meta]) => (
            <option key={value} value={value}>
              {meta.label}
            </option>
          ))}
        </Select>
      </div>

      {query.isError ? (
        <ErrorState message="Could not load subscriptions." onRetry={() => void query.refetch()} />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Subscription</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Company</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Status</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium md:table-cell">Billing</th>
                  <th scope="col" className="hidden whitespace-nowrap px-4 py-2.5 font-medium lg:table-cell">Next invoice</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">MRR</th>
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
                  : query.data.items.map((s) => (
                      <tr key={s.id} className="cursor-pointer hover:bg-muted/40" onClick={() => void navigate({ to: '/subscriptions/$subscriptionId', params: { subscriptionId: s.id } })}>
                        <td className="px-4 py-3">
                          <Link to="/subscriptions/$subscriptionId" params={{ subscriptionId: s.id }} className="whitespace-nowrap font-mono font-medium hover:underline" onClick={(e) => e.stopPropagation()}>
                            {subscriptionNumber(s.number)}
                          </Link>
                          <p className="text-xs text-muted-foreground">since {formatDate(s.startDate)}</p>
                        </td>
                        <td className="px-4 py-3">{s.companyName}</td>
                        <td className="px-4 py-3">
                          <Badge tone={SUBSCRIPTION_STATUS_META[s.status].tone}>{SUBSCRIPTION_STATUS_META[s.status].label}</Badge>
                        </td>
                        <td className="hidden px-4 py-3 text-muted-foreground md:table-cell">
                          {CYCLE_LABEL[s.billingCycle]} · {formatAmount(s.amountPerCycle, s.currency)}/{CYCLE_UNIT[s.billingCycle]}
                        </td>
                        <td className="hidden whitespace-nowrap px-4 py-3 text-muted-foreground lg:table-cell">
                          {s.status === 'Canceled' ? '—' : s.cancelAtPeriodEnd ? `Ends ${formatDate(s.currentPeriodEnd)}` : formatDate(s.nextBillingDate)}
                        </td>
                        <td className="whitespace-nowrap px-4 py-3 text-right font-medium tabular-nums">{formatAmount(s.mrr, s.currency)}</td>
                      </tr>
                    ))}
              </tbody>
            </table>
          </div>
          {!query.isPending && query.data.items.length === 0 && (
            <div className="p-6">
              <EmptyState icon={<Repeat />} title="No subscriptions match" description="Subscriptions start when customers sign quotes with recurring products." />
            </div>
          )}
        </Card>
      )}

      {query.data && (
        <Pagination page={query.data.page} totalPages={query.data.totalPages ?? 1} totalCount={query.data.totalCount} label={['subscription', 'subscriptions']} onPageChange={(page) => onSearchChange({ ...search, page })} />
      )}
    </div>
  )
}
