import { Link } from '@tanstack/react-router'
import { CalendarClock, ScrollText } from 'lucide-react'
import { useListContracts, useListRenewals } from '@/api/generated/endpoints/contracts/contracts'
import { Badge, Card, CardContent, CardDescription, CardHeader, CardTitle, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { CONTRACT_STATUS_META, contractNumber, renewalTone } from '@/lib/cpq'
import { formatDate, formatMoney } from '@/lib/format'

/** Contracts for one company (company detail page). */
export function CompanyContractsCard({ companyId }: { companyId: string }) {
  const query = useListContracts({ companyId, pageSize: 20 })
  return (
    <Card>
      <CardHeader>
        <CardTitle>Contracts</CardTitle>
      </CardHeader>
      <CardContent>
        {query.isPending ? (
          <Skeleton className="h-12 w-full" />
        ) : query.isError ? (
          <ErrorState message="Could not load contracts." onRetry={() => void query.refetch()} />
        ) : query.data.items.length === 0 ? (
          <EmptyState icon={<ScrollText />} title="No contracts yet" description="A contract is created when this company signs a quote." />
        ) : (
          <ul className="divide-y">
            {query.data.items.map((c) => (
              <li key={c.id} className="flex items-center justify-between gap-3 py-2.5">
                <div className="min-w-0">
                  <Link to="/contracts/$contractId" params={{ contractId: c.id }} className="block truncate text-sm font-medium hover:underline">
                    {contractNumber(c.number)} — {c.title}
                  </Link>
                  <p className="mt-0.5 text-xs text-muted-foreground">
                    {formatDate(c.startDate)} – {formatDate(c.endDate)}
                  </p>
                </div>
                <Badge tone={CONTRACT_STATUS_META[c.status].tone}>{CONTRACT_STATUS_META[c.status].label}</Badge>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  )
}

/** Home page: active contracts ending in the next 90 days. */
export function UpcomingRenewalsCard() {
  const query = useListRenewals({ days: 90 })
  return (
    <Card>
      <CardHeader className="flex-row items-center justify-between">
        <div>
          <CardTitle className="flex items-center gap-2">
            <CalendarClock className="size-4 text-primary" aria-hidden /> Renewals in the next 90 days
          </CardTitle>
          <CardDescription>Contracts approaching their end date.</CardDescription>
        </div>
        <Link to="/contracts" search={{ view: 'calendar' }} className="text-sm text-primary hover:underline">
          Calendar
        </Link>
      </CardHeader>
      <CardContent>
        {query.isPending ? (
          <Skeleton className="h-16 w-full" />
        ) : query.isError ? (
          <ErrorState message="Could not load renewals." onRetry={() => void query.refetch()} />
        ) : query.data.length === 0 ? (
          <p className="text-sm text-muted-foreground">Nothing renews in the next 90 days.</p>
        ) : (
          <ul className="divide-y">
            {query.data.slice(0, 6).map((c) => (
              <li key={c.id} className="flex items-center justify-between gap-3 py-2">
                <div className="min-w-0">
                  <Link to="/contracts/$contractId" params={{ contractId: c.id }} className="block truncate text-sm font-medium hover:underline">
                    {c.companyName}
                  </Link>
                  <p className="text-xs text-muted-foreground">
                    {contractNumber(c.number)} · {formatMoney(c.annualRecurringValue, c.currency)}/yr
                  </p>
                </div>
                <Badge tone={renewalTone(c.daysUntilEnd)}>{c.daysUntilEnd}d</Badge>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  )
}
