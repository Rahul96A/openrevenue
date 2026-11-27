import { useEffect, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { PlayCircle, Receipt, Search } from 'lucide-react'
import { toast } from 'sonner'
import { runBilling } from '@/api/generated/endpoints/admin/admin'
import { useGetBillingSummary, useListInvoices } from '@/api/generated/endpoints/invoices/invoices'
import type { BillingSummaryDto, InvoiceStatus } from '@/api/generated/model'
import { InvoiceStatusBadge } from '@/components/billing/InvoiceDocument'
import { Button } from '@/components/ui/button'
import { PageHeader, Pagination, Select } from '@/components/ui/form'
import { Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { formatAmount, INVOICE_STATUS_META, invoiceNumber } from '@/lib/billing'
import { formatCompactMoney, formatDate, plural } from '@/lib/format'
import { useDebounced } from '@/lib/hooks'
import { ROLES } from '@/lib/roles'
import { cn } from '@/lib/utils'

export interface InvoicesSearch {
  search?: string
  status?: InvoiceStatus
  open?: boolean
  page?: number
}

export function InvoicesPage({ search, onSearchChange }: { search: InvoicesSearch; onSearchChange: (next: InvoicesSearch) => void }) {
  const { hasRole } = useAuth()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [running, setRunning] = useState(false)
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined, page: undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const query = useListInvoices(
    { search: search.search, status: search.status, openOnly: search.open, page: search.page ?? 1, pageSize: 25 },
    { query: { placeholderData: (previous) => previous } },
  )

  const run = async () => {
    setRunning(true)
    try {
      const r = await runBilling()
      await invalidateApi(queryClient, '/api/invoices', '/api/subscriptions', '/api/activities')
      toast.success(
        r.invoicesCreated > 0
          ? `Billing run: ${plural(r.invoicesCreated, 'invoice')} issued (${formatAmount(r.invoicedAmount)}), ${r.invoicesMarkedOverdue} marked overdue`
          : `Billing run: nothing due today${r.invoicesMarkedOverdue ? `, ${r.invoicesMarkedOverdue} marked overdue` : ''}${r.subscriptionsCanceled ? `, ${plural(r.subscriptionsCanceled, 'subscription')} ended` : ''}`,
      )
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setRunning(false)
    }
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader
        title="Invoices"
        description="Subscriptions are billed in advance by the daily billing run. Customers pay by card from the emailed link or the portal."
        actions={
          hasRole(ROLES.Admin, ROLES.Finance) && (
            <Button onClick={() => void run()} loading={running} title="Runs the daily billing job now for this workspace">
              <PlayCircle aria-hidden /> Run billing
            </Button>
          )
        }
      />

      <SummaryRow />

      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter invoices" placeholder="Invoice number or company" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <Select
          aria-label="Status"
          className="sm:w-48"
          value={search.open ? 'open' : (search.status ?? '')}
          onChange={(e) => {
            const v = e.target.value
            onSearchChange({ ...search, status: v && v !== 'open' ? (v as InvoiceStatus) : undefined, open: v === 'open' || undefined, page: undefined })
          }}
        >
          <option value="">All invoices</option>
          <option value="open">Unpaid (open, partial, overdue)</option>
          {Object.entries(INVOICE_STATUS_META)
            .filter(([value]) => value !== 'Draft')
            .map(([value, meta]) => (
              <option key={value} value={value}>
                {meta.label}
              </option>
            ))}
        </Select>
      </div>

      {query.isError ? (
        <ErrorState message="Could not load invoices." onRetry={() => void query.refetch()} />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Invoice</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Company</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Status</th>
                  <th scope="col" className="hidden whitespace-nowrap px-4 py-2.5 font-medium md:table-cell">Issued</th>
                  <th scope="col" className="hidden whitespace-nowrap px-4 py-2.5 font-medium md:table-cell">Due</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">Total</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">Due now</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {query.isPending
                  ? Array.from({ length: 10 }, (_, i) => (
                      <tr key={i}>
                        <td colSpan={7} className="px-4 py-3">
                          <Skeleton className="h-5 w-full" />
                        </td>
                      </tr>
                    ))
                  : query.data.items.map((inv) => (
                      <tr key={inv.id} className="cursor-pointer hover:bg-muted/40" onClick={() => void navigate({ to: '/invoices/$invoiceId', params: { invoiceId: inv.id } })}>
                        <td className="px-4 py-3">
                          <Link to="/invoices/$invoiceId" params={{ invoiceId: inv.id }} className="whitespace-nowrap font-mono font-medium hover:underline" onClick={(e) => e.stopPropagation()}>
                            {invoiceNumber(inv.number)}
                          </Link>
                        </td>
                        <td className="px-4 py-3">{inv.companyName}</td>
                        <td className="px-4 py-3">
                          <InvoiceStatusBadge status={inv.status} daysOverdue={inv.daysOverdue} />
                        </td>
                        <td className="hidden whitespace-nowrap px-4 py-3 text-muted-foreground md:table-cell">{formatDate(inv.issueDate)}</td>
                        <td className="hidden whitespace-nowrap px-4 py-3 text-muted-foreground md:table-cell">{formatDate(inv.dueDate)}</td>
                        <td className="whitespace-nowrap px-4 py-3 text-right tabular-nums">{formatAmount(inv.total, inv.currency)}</td>
                        <td className={cn('whitespace-nowrap px-4 py-3 text-right font-medium tabular-nums', inv.amountDue === 0 && 'text-muted-foreground')}>
                          {formatAmount(inv.amountDue, inv.currency)}
                        </td>
                      </tr>
                    ))}
              </tbody>
            </table>
          </div>
          {!query.isPending && query.data.items.length === 0 && (
            <div className="p-6">
              <EmptyState icon={<Receipt />} title="No invoices match" description="Invoices are created by the billing run from active subscriptions." />
            </div>
          )}
        </Card>
      )}

      {query.data && (
        <Pagination page={query.data.page} totalPages={query.data.totalPages ?? 1} totalCount={query.data.totalCount} label={['invoice', 'invoices']} onPageChange={(page) => onSearchChange({ ...search, page })} />
      )}
    </div>
  )
}

function SummaryRow() {
  const query = useGetBillingSummary()
  if (query.isError) return <ErrorState message="Could not load billing numbers." onRetry={() => void query.refetch()} />
  if (query.isPending)
    return (
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        {[0, 1, 2, 3].map((i) => (
          <Skeleton key={i} className="h-20" />
        ))}
      </div>
    )
  const s = query.data
  const tiles = [
    { label: 'MRR', value: formatCompactMoney(s.mrr, s.currency), hint: plural(s.activeSubscriptions, 'active subscription') },
    { label: 'Open receivables', value: formatCompactMoney(s.openReceivables, s.currency), hint: 'Unpaid balance across invoices' },
    { label: 'Overdue', value: formatCompactMoney(s.overdueReceivables, s.currency), hint: plural(s.overdueCount, 'invoice'), danger: s.overdueCount > 0 },
    { label: 'Collected (30 days)', value: formatCompactMoney(s.collectedLast30Days, s.currency), hint: `${formatCompactMoney(s.invoicedThisMonth, s.currency)} invoiced this month` },
  ]
  return (
    <div className="grid gap-3 xl:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
      <dl className="grid grid-cols-2 gap-3 md:grid-cols-4">
        {tiles.map((t) => (
          <div key={t.label} className="rounded-xl border bg-card px-4 py-3">
            <dt className="text-xs text-muted-foreground">{t.label}</dt>
            <dd className={cn('mt-1 text-lg font-semibold tabular-nums', t.danger && 'text-destructive')}>{t.value}</dd>
            <dd className="text-xs text-muted-foreground">{t.hint}</dd>
          </div>
        ))}
      </dl>
      <AgingCard summary={s} />
    </div>
  )
}

const AGING_COLORS = ['bg-primary', 'bg-warning', 'bg-accent', 'bg-destructive/70', 'bg-destructive']

/** Receivables by age: one stacked bar plus a labelled legend (values are always shown as text). */
function AgingCard({ summary }: { summary: BillingSummaryDto }) {
  const total = summary.aging.reduce((sum, b) => sum + b.amount, 0)
  return (
    <div className="rounded-xl border bg-card px-4 py-3">
      <p className="text-xs text-muted-foreground">Receivables aging</p>
      <div className="mt-2 flex h-2.5 overflow-hidden rounded-full bg-muted" role="img" aria-label="Receivables by days past due">
        {total > 0 &&
          summary.aging.map((b, i) => (b.amount > 0 ? <div key={b.label} className={AGING_COLORS[i]} style={{ width: `${(b.amount / total) * 100}%` }} title={`${b.label}: ${formatAmount(b.amount, summary.currency)}`} /> : null))}
      </div>
      <ul className="mt-2 grid grid-cols-2 gap-x-3 gap-y-0.5 text-xs">
        {summary.aging.map((b, i) => (
          <li key={b.label} className="flex items-center justify-between gap-2">
            <span className="flex items-center gap-1.5 text-muted-foreground">
              <span className={cn('size-2 rounded-full', AGING_COLORS[i])} aria-hidden />
              {b.label}
            </span>
            <span className="tabular-nums">{formatCompactMoney(b.amount, summary.currency)}</span>
          </li>
        ))}
      </ul>
    </div>
  )
}
