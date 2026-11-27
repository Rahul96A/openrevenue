import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { CalendarClock, List, PlayCircle, ScrollText, Search } from 'lucide-react'
import { toast } from 'sonner'
import { useListContracts, useListRenewals } from '@/api/generated/endpoints/contracts/contracts'
import { runContractRenewals } from '@/api/generated/endpoints/admin/admin'
import type { ContractStatus, ContractSummaryDto } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { PageHeader, Pagination, Select } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { CONTRACT_STATUS_META, contractNumber, RENEWAL_LABEL, renewalTone } from '@/lib/cpq'
import { formatDate, formatMoney, plural } from '@/lib/format'
import { useDebounced } from '@/lib/hooks'
import { ROLES } from '@/lib/roles'
import { cn } from '@/lib/utils'

export interface ContractsSearch {
  view?: 'list' | 'calendar'
  search?: string
  status?: ContractStatus
  ending?: number
  page?: number
}

export function ContractsPage({ search, onSearchChange }: { search: ContractsSearch; onSearchChange: (next: ContractsSearch) => void }) {
  const { hasRole } = useAuth()
  const queryClient = useQueryClient()
  const [running, setRunning] = useState(false)
  const view = search.view ?? 'list'

  const runRenewals = async () => {
    setRunning(true)
    try {
      const r = await runContractRenewals()
      await invalidateApi(queryClient, '/api/contracts', '/api/tasks', '/api/activities', '/api/crm')
      toast.success(`Renewal check done: ${plural(r.alertsCreated, 'alert')} created, ${r.autoRenewed} auto-renewed, ${r.expired} expired`)
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setRunning(false)
    }
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader
        title="Contracts"
        description="Created automatically when a customer signs a quote. Renewal alerts fire 90, 60 and 30 days before the end date."
        actions={
          <>
            <div role="tablist" aria-label="View" className="flex rounded-md border p-0.5">
              {(
                [
                  ['list', 'List', List],
                  ['calendar', 'Renewal calendar', CalendarClock],
                ] as const
              ).map(([value, label, Icon]) => (
                <button
                  key={value}
                  role="tab"
                  type="button"
                  aria-selected={view === value}
                  onClick={() => onSearchChange({ ...search, view: value, page: undefined })}
                  className={cn('flex items-center gap-1.5 rounded px-2.5 py-1 text-sm font-medium', view === value ? 'bg-secondary text-secondary-foreground' : 'text-muted-foreground hover:text-foreground')}
                >
                  <Icon className="size-4" aria-hidden /> {label}
                </button>
              ))}
            </div>
            {hasRole(ROLES.Admin) && (
              <Button variant="outline" onClick={() => void runRenewals()} loading={running} title="Runs the daily renewal job now for this workspace">
                <PlayCircle aria-hidden /> Run renewal check
              </Button>
            )}
          </>
        }
      />
      {view === 'calendar' ? <RenewalCalendar /> : <ContractList search={search} onSearchChange={onSearchChange} />}
    </div>
  )
}

function ContractList({ search, onSearchChange }: { search: ContractsSearch; onSearchChange: (next: ContractsSearch) => void }) {
  const navigate = useNavigate()
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined, page: undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const query = useListContracts(
    { search: search.search, status: search.status, endingWithinDays: search.ending, page: search.page ?? 1, pageSize: 25 },
    { query: { placeholderData: (previous) => previous } },
  )

  return (
    <div className="space-y-4">
      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter contracts" placeholder="Contract number, title or company" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <Select aria-label="Status" className="sm:w-44" value={search.status ?? ''} onChange={(e) => onSearchChange({ ...search, status: (e.target.value || undefined) as ContractStatus | undefined, page: undefined })}>
          <option value="">All statuses</option>
          {Object.entries(CONTRACT_STATUS_META).map(([value, meta]) => (
            <option key={value} value={value}>
              {meta.label}
            </option>
          ))}
        </Select>
        <Select aria-label="Ending within" className="sm:w-48" value={search.ending ?? ''} onChange={(e) => onSearchChange({ ...search, ending: e.target.value ? Number(e.target.value) : undefined, page: undefined })}>
          <option value="">Any end date</option>
          <option value="30">Ending within 30 days</option>
          <option value="60">Ending within 60 days</option>
          <option value="90">Ending within 90 days</option>
          <option value="180">Ending within 6 months</option>
        </Select>
      </div>

      {query.isError ? (
        <ErrorState message="Could not load contracts." onRetry={() => void query.refetch()} />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Contract</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium md:table-cell">Company</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Status</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 font-medium">Term</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium lg:table-cell">Renewal</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">ARR</th>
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
                  : query.data.items.map((c) => (
                      <tr key={c.id} className="cursor-pointer hover:bg-muted/40" onClick={() => void navigate({ to: '/contracts/$contractId', params: { contractId: c.id } })}>
                        <td className="px-4 py-3">
                          <Link to="/contracts/$contractId" params={{ contractId: c.id }} className="font-medium hover:underline" onClick={(e) => e.stopPropagation()}>
                            {c.title}
                          </Link>
                          <p className="font-mono text-xs text-muted-foreground">
                            {contractNumber(c.number)}
                            {c.hasSignature && ' · e-signed'}
                          </p>
                        </td>
                        <td className="hidden px-4 py-3 md:table-cell">{c.companyName}</td>
                        <td className="px-4 py-3">
                          <Badge tone={CONTRACT_STATUS_META[c.status].tone}>{CONTRACT_STATUS_META[c.status].label}</Badge>
                        </td>
                        <td className="whitespace-nowrap px-4 py-3 text-muted-foreground">
                          {formatDate(c.startDate)} – {formatDate(c.endDate)}
                          {c.status === 'Active' && (
                            <Badge tone={renewalTone(c.daysUntilEnd)} className="ml-2">
                              {c.daysUntilEnd} days left
                            </Badge>
                          )}
                        </td>
                        <td className="hidden px-4 py-3 text-muted-foreground lg:table-cell">{RENEWAL_LABEL[c.renewalType]}</td>
                        <td className="whitespace-nowrap px-4 py-3 text-right font-medium tabular-nums">{formatMoney(c.annualRecurringValue, c.currency)}</td>
                      </tr>
                    ))}
              </tbody>
            </table>
          </div>
          {!query.isPending && query.data.items.length === 0 && (
            <div className="p-6">
              <EmptyState icon={<ScrollText />} title="No contracts match" description="Contracts appear here when customers sign quotes." />
            </div>
          )}
        </Card>
      )}

      {query.data && (
        <Pagination page={query.data.page} totalPages={query.data.totalPages ?? 1} totalCount={query.data.totalCount} label={['contract', 'contracts']} onPageChange={(page) => onSearchChange({ ...search, page })} />
      )}
    </div>
  )
}

/** Next 12 months of active contracts, grouped by end month, with 30/60/90-day urgency. */
function RenewalCalendar() {
  const query = useListRenewals({ days: 365 })
  const months = useMemo(() => {
    const groups = new Map<string, ContractSummaryDto[]>()
    for (const c of query.data ?? []) {
      const key = c.endDate.slice(0, 7)
      groups.set(key, [...(groups.get(key) ?? []), c])
    }
    return [...groups.entries()]
  }, [query.data])

  if (query.isPending) return <Skeleton className="h-80 w-full" />
  if (query.isError) return <ErrorState message="Could not load renewals." onRetry={() => void query.refetch()} />
  if (months.length === 0) return <EmptyState icon={<CalendarClock />} title="No renewals in the next 12 months" />

  const soon = (query.data ?? []).filter((c) => c.daysUntilEnd <= 90)
  const arrAtRisk = soon.reduce((s, c) => s + c.annualRecurringValue, 0)

  return (
    <div className="space-y-5">
      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        {[
          ['Next 30 days', (query.data ?? []).filter((c) => c.daysUntilEnd <= 30).length],
          ['Next 60 days', (query.data ?? []).filter((c) => c.daysUntilEnd <= 60).length],
          ['Next 90 days', soon.length],
          ['ARR renewing in 90 days', formatMoney(arrAtRisk, soon[0]?.currency ?? 'USD')],
        ].map(([label, value]) => (
          <div key={label} className="rounded-xl border bg-card px-4 py-3">
            <dt className="text-xs text-muted-foreground">{label}</dt>
            <dd className="mt-1 text-lg font-semibold tabular-nums">{value}</dd>
          </div>
        ))}
      </dl>
      <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        {months.map(([month, contracts]) => (
          <Card key={month} className="overflow-hidden">
            <div className="flex items-center justify-between border-b bg-muted/40 px-4 py-2.5">
              <h3 className="font-semibold">{formatDate(`${month}-01`, { month: 'long', year: 'numeric' })}</h3>
              <span className="text-xs text-muted-foreground">{plural(contracts.length, 'renewal')}</span>
            </div>
            <ul className="divide-y">
              {contracts.map((c) => (
                <li key={c.id} className="flex items-start justify-between gap-3 px-4 py-2.5">
                  <div className="min-w-0">
                    <Link to="/contracts/$contractId" params={{ contractId: c.id }} className="block truncate text-sm font-medium hover:underline">
                      {c.companyName}
                    </Link>
                    <p className="text-xs text-muted-foreground">
                      {contractNumber(c.number)} · ends {formatDate(c.endDate, { month: 'short', day: 'numeric' })} · {RENEWAL_LABEL[c.renewalType]}
                    </p>
                  </div>
                  <div className="shrink-0 text-right">
                    <Badge tone={renewalTone(c.daysUntilEnd)}>{c.daysUntilEnd}d</Badge>
                    <p className="mt-1 text-xs tabular-nums text-muted-foreground">{formatMoney(c.annualRecurringValue, c.currency)}</p>
                  </div>
                </li>
              ))}
            </ul>
          </Card>
        ))}
      </div>
    </div>
  )
}
