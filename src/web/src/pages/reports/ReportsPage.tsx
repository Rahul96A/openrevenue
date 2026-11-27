import { useState, type ReactNode } from 'react'
import { Link } from '@tanstack/react-router'
import { BarChart3, Download, Radio, Table2 } from 'lucide-react'
import { toast } from 'sonner'
import { useGetRevenueDashboard } from '@/api/generated/endpoints/reports/reports'
import type { ReportKind, RevenueDashboardDto } from '@/api/generated/model'
import { apiDownload } from '@/api/http'
import { AgingChart, Legend, MoneyFlowChart, MrrChart, PipelineChart } from '@/components/reports/charts'
import { Button } from '@/components/ui/button'
import { Field, PageHeader, Select } from '@/components/ui/form'
import { Card, CardContent, CardDescription, CardHeader, CardTitle, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { problemMessage } from '@/lib/api-helpers'
import { formatAmount } from '@/lib/billing'
import { stageMeta } from '@/lib/crm'
import { formatCompactMoney, formatDate, formatDateTime, plural } from '@/lib/format'
import { RANGE_PRESETS, resolveRange, SERIES, type RangePreset, type ReportsSearch } from '@/lib/reports'
import { cn } from '@/lib/utils'

export function ReportsPage({ search, onSearchChange }: { search: ReportsSearch; onSearchChange: (next: ReportsSearch) => void }) {
  const range = resolveRange(search)
  const params = { from: range.from, to: range.to, ownerId: search.owner, productId: search.product }
  const query = useGetRevenueDashboard(params, { query: { placeholderData: (previous) => previous } })
  const d = query.data

  const download = async (kind: ReportKind) => {
    const qs = new URLSearchParams(Object.entries(params).filter((e): e is [string, string] => !!e[1]))
    try {
      await apiDownload(`/api/reports/${kind}/csv?${qs}`, `openrevenue-${kind.toLowerCase()}.csv`)
    } catch (error) {
      toast.error(problemMessage(error))
    }
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader
        title="Revenue reports"
        description="From quote to cash: what was quoted, billed and collected, recurring revenue, receivables and pipeline."
        actions={
          <Button variant="outline" onClick={() => void download('Summary')}>
            <Download aria-hidden /> Export summary
          </Button>
        }
      />

      <Filters search={search} onSearchChange={onSearchChange} dashboard={d} range={range} />

      {query.isError ? (
        <ErrorState message={problemMessage(query.error, 'Could not load reports.')} onRetry={() => void query.refetch()} />
      ) : !d ? (
        <LoadingState />
      ) : (
        <div className={cn('space-y-5 transition-opacity', query.isFetching && 'opacity-70')} aria-busy={query.isFetching}>
          <p className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
            <span className="inline-flex items-center gap-1">
              <Radio className="size-3 text-success" aria-hidden /> Live · updated {formatDateTime(d.generatedAt)}
            </span>
            <span>Revenue excludes tax; receivables include it.</span>
            <span>MRR as of {formatDate(d.filter.to < d.generatedAt.slice(0, 10) ? d.filter.to : d.generatedAt.slice(0, 10))}.</span>
            {search.product && <span>Pipeline, win rate and receivables aren’t product-specific.</span>}
          </p>
          <KpiTiles d={d} />

          <div className="grid gap-5 xl:grid-cols-[minmax(0,1.7fr)_minmax(0,1fr)]">
            <ChartCard
              title="Quoted vs billed vs collected"
              description="Per month. Quoted is first-year value of quotes sent."
              kind="Trend"
              onExport={download}
              legend={<Legend items={[SERIES.quoted, SERIES.billed, SERIES.collected]} />}
              table={{
                columns: ['Month', 'Quoted', 'Billed', 'Collected'],
                rows: d.trend.map((p) => [formatDate(`${p.month}-01`, { month: 'short', year: 'numeric' }), formatAmount(p.quoted, d.summary.currency), formatAmount(p.billed, d.summary.currency), formatAmount(p.collected, d.summary.currency)]),
              }}
              empty={d.trend.every((p) => p.quoted === 0 && p.billed === 0 && p.collected === 0)}
            >
              <MoneyFlowChart data={d.trend} currency={d.summary.currency} />
            </ChartCard>
            <ChartCard
              title="Receivables aging"
              description="Unpaid balance by days past due (as of today)."
              kind="ArAging"
              onExport={download}
              table={{ columns: ['Days past due', 'Amount', 'Invoices'], rows: d.aging.map((b) => [b.label, formatAmount(b.amount, d.summary.currency), String(b.count)]) }}
              empty={d.aging.every((b) => b.amount === 0)}
              emptyText="No open receivables."
            >
              <AgingChart data={d.aging} currency={d.summary.currency} />
            </ChartCard>
          </div>

          <div className="grid gap-5 lg:grid-cols-2">
            <ChartCard
              title="Monthly recurring revenue"
              description="MRR at each month end; hover for new and churned MRR."
              kind="Trend"
              onExport={download}
              table={{
                columns: ['Month', 'MRR', 'New MRR', 'Churned MRR'],
                rows: d.trend.map((p) => [formatDate(`${p.month}-01`, { month: 'short', year: 'numeric' }), formatAmount(p.mrr, d.summary.currency), formatAmount(p.newMrr, d.summary.currency), formatAmount(p.churnedMrr, d.summary.currency)]),
              }}
              empty={d.trend.every((p) => p.mrr === 0)}
              emptyText="No recurring revenue in this range."
            >
              <MrrChart data={d.trend} currency={d.summary.currency} />
            </ChartCard>
            <ChartCard
              title="Open pipeline by stage"
              description="Deals not yet won or lost (current)."
              kind="Pipeline"
              onExport={download}
              table={{ columns: ['Stage', 'Deals', 'Amount', 'Weighted'], rows: d.pipeline.map((s) => [stageMeta(s.stage).label, String(s.count), formatAmount(s.amount, d.summary.currency), formatAmount(s.weighted, d.summary.currency)]) }}
              empty={d.pipeline.every((s) => s.count === 0)}
              emptyText="No open deals."
            >
              <PipelineChart data={d.pipeline} currency={d.summary.currency} />
            </ChartCard>
          </div>

          <div className="grid gap-5 lg:grid-cols-2">
            <TableCard
              title="Top customers"
              description="By revenue billed in the range."
              kind="TopCustomers"
              onExport={download}
              columns={['Customer', 'Billed', 'Collected', 'Open AR', 'MRR']}
              rows={d.topCustomers.map((c) => [
                <Link key="c" to="/companies/$companyId" params={{ companyId: c.companyId }} className="font-medium hover:underline">
                  {c.companyName}
                </Link>,
                formatCompactMoney(c.billed, d.summary.currency),
                formatCompactMoney(c.collected, d.summary.currency),
                formatCompactMoney(c.openReceivables, d.summary.currency),
                formatCompactMoney(c.mrr, d.summary.currency),
              ])}
              emptyText="No billing in this range."
            />
            <div className="space-y-5">
              <TableCard
                title="Win rate by rep"
                description="Deals closed in the range."
                kind="WinRate"
                onExport={download}
                columns={['Rep', 'Won', 'Lost', 'Win rate', 'Won amount']}
                rows={d.winRates.map((r) => [r.ownerName, String(r.won), String(r.lost), `${r.winRatePercent}%`, formatCompactMoney(r.wonAmount, d.summary.currency)])}
                emptyText="No deals closed in this range."
              />
              <TableCard
                title="Revenue by product"
                description="Billed and collected in the range; MRR now."
                kind="Products"
                onExport={download}
                columns={['Product', 'Billed', 'Collected', 'MRR']}
                rows={d.products.map((p) => [p.productName, formatCompactMoney(p.billed, d.summary.currency), formatCompactMoney(p.collected, d.summary.currency), formatCompactMoney(p.mrr, d.summary.currency)])}
                emptyText="No product revenue in this range."
              />
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

function Filters({ search, onSearchChange, dashboard, range }: { search: ReportsSearch; onSearchChange: (next: ReportsSearch) => void; dashboard?: RevenueDashboardDto; range: { from: string; to: string } }) {
  const preset = search.range ?? '12m'
  return (
    <div className="flex flex-col gap-3 rounded-xl border bg-card p-3 md:flex-row md:flex-wrap md:items-end">
      <Field label="Date range" htmlFor="r-range" className="md:w-44">
        <Select id="r-range" value={preset} onChange={(e) => onSearchChange({ ...search, range: e.target.value as RangePreset, ...(e.target.value === 'custom' ? range : { from: undefined, to: undefined }) })}>
          {RANGE_PRESETS.map((p) => (
            <option key={p.value} value={p.value}>
              {p.label}
            </option>
          ))}
        </Select>
      </Field>
      {preset === 'custom' ? (
        <>
          <Field label="From" htmlFor="r-from" className="md:w-40">
            <Input id="r-from" type="date" value={range.from} max={range.to} onChange={(e) => e.target.value && onSearchChange({ ...search, from: e.target.value })} />
          </Field>
          <Field label="To" htmlFor="r-to" className="md:w-40">
            <Input id="r-to" type="date" value={range.to} min={range.from} onChange={(e) => e.target.value && onSearchChange({ ...search, to: e.target.value })} />
          </Field>
        </>
      ) : (
        <p className="pb-2 text-sm text-muted-foreground md:w-48">
          {formatDate(range.from)} – {formatDate(range.to)}
        </p>
      )}
      <Field label="Rep" htmlFor="r-owner" className="md:w-48">
        <Select id="r-owner" value={search.owner ?? ''} onChange={(e) => onSearchChange({ ...search, owner: e.target.value || undefined })}>
          <option value="">All reps</option>
          {dashboard?.reps.map((r) => (
            <option key={r.id} value={r.id}>
              {r.name}
            </option>
          ))}
        </Select>
      </Field>
      <Field label="Product" htmlFor="r-product" className="md:w-56">
        <Select id="r-product" value={search.product ?? ''} onChange={(e) => onSearchChange({ ...search, product: e.target.value || undefined })}>
          <option value="">All products</option>
          {dashboard?.productOptions.map((p) => (
            <option key={p.id} value={p.id}>
              {p.name}
            </option>
          ))}
        </Select>
      </Field>
      {(search.owner || search.product || (search.range && search.range !== '12m')) && (
        <Button variant="ghost" size="sm" className="md:mb-0.5" onClick={() => onSearchChange({})}>
          Reset filters
        </Button>
      )}
    </div>
  )
}

function KpiTiles({ d }: { d: RevenueDashboardDto }) {
  const s = d.summary
  const c = s.currency
  const netNew = s.newMrr - s.churnedMrr
  const tiles: { label: string; value: string; hint: string; tone?: 'danger' }[] = [
    { label: 'Quoted', value: formatCompactMoney(s.quoted, c), hint: 'First-year value of quotes sent' },
    { label: 'Billed', value: formatCompactMoney(s.billed, c), hint: 'Invoiced, excluding tax' },
    { label: 'Collected', value: formatCompactMoney(s.collected, c), hint: 'Payments received, excluding tax' },
    { label: 'MRR', value: formatCompactMoney(s.mrr, c), hint: `ARR ${formatCompactMoney(s.arr, c)} · ${plural(s.activeSubscriptions, 'subscription')}` },
    {
      label: 'Net new MRR',
      value: `${netNew >= 0 ? '+' : '−'}${formatCompactMoney(Math.abs(netNew), c)}`,
      hint: `${formatCompactMoney(s.newMrr, c)} new · ${formatCompactMoney(s.churnedMrr, c)} churned (${s.churnRatePercent}%, ${plural(s.subscriptionsChurned, 'customer')})`,
      tone: netNew < 0 ? 'danger' : undefined,
    },
    { label: 'Open receivables', value: formatCompactMoney(s.openReceivables, c), hint: `${formatCompactMoney(s.overdueReceivables, c)} overdue` },
    { label: 'DSO', value: `${s.dsoDays} days`, hint: 'Days sales outstanding, trailing 90 days' },
    { label: 'Win rate', value: `${s.winRatePercent}%`, hint: `${s.dealsWon} won · ${s.dealsLost} lost · ${formatCompactMoney(s.openPipeline, c)} open pipeline` },
  ]
  return (
    <dl className="grid grid-cols-2 gap-3 md:grid-cols-4">
      {tiles.map((t) => (
        <div key={t.label} className="rounded-xl border bg-card px-4 py-3">
          <dt className="text-xs text-muted-foreground">{t.label}</dt>
          <dd className={cn('mt-1 text-xl font-semibold tabular-nums', t.tone === 'danger' && 'text-destructive')}>{t.value}</dd>
          <dd className="mt-0.5 text-xs text-muted-foreground">{t.hint}</dd>
        </div>
      ))}
    </dl>
  )
}

function CardActions({ view, onView, onExport }: { view?: 'chart' | 'table'; onView?: (v: 'chart' | 'table') => void; onExport: () => void }) {
  return (
    <div className="flex shrink-0 items-center gap-1">
      {view && onView && (
        <Button
          variant="ghost"
          size="sm"
          onClick={() => onView(view === 'chart' ? 'table' : 'chart')}
          aria-label={view === 'chart' ? 'Show as table' : 'Show as chart'}
          title={view === 'chart' ? 'Show as table' : 'Show as chart'}
        >
          {view === 'chart' ? <Table2 aria-hidden /> : <BarChart3 aria-hidden />}
        </Button>
      )}
      <Button variant="ghost" size="sm" onClick={onExport} aria-label="Download CSV" title="Download CSV">
        <Download aria-hidden /> CSV
      </Button>
    </div>
  )
}

function DataTable({ columns, rows }: { columns: string[]; rows: ReactNode[][] }) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-sm">
        <thead className="border-y bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
          <tr>
            {columns.map((c, i) => (
              <th key={c} scope="col" className={cn('whitespace-nowrap px-4 py-2 font-medium', i > 0 && 'text-right')}>
                {c}
              </th>
            ))}
          </tr>
        </thead>
        <tbody className="divide-y">
          {rows.map((row, r) => (
            <tr key={r}>
              {row.map((cell, i) => (
                <td key={i} className={cn('px-4 py-2', i > 0 && 'text-right tabular-nums')}>
                  {cell}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function ChartCard({
  title,
  description,
  kind,
  onExport,
  legend,
  table,
  empty,
  emptyText = 'No data in this range.',
  children,
}: {
  title: string
  description: string
  kind: ReportKind
  onExport: (kind: ReportKind) => void
  legend?: ReactNode
  table: { columns: string[]; rows: string[][] }
  empty: boolean
  emptyText?: string
  children: ReactNode
}) {
  const [view, setView] = useState<'chart' | 'table'>('chart')
  return (
    <Card className="overflow-hidden">
      <CardHeader className="flex-row items-start justify-between gap-3">
        <div>
          <CardTitle>{title}</CardTitle>
          <CardDescription>{description}</CardDescription>
        </div>
        <CardActions view={view} onView={setView} onExport={() => onExport(kind)} />
      </CardHeader>
      {empty ? (
        <CardContent>
          <EmptyState icon={<BarChart3 />} title={emptyText} />
        </CardContent>
      ) : view === 'table' ? (
        <div className="pb-2">
          <DataTable columns={table.columns} rows={table.rows} />
        </div>
      ) : (
        <CardContent className="space-y-3">
          {legend}
          {children}
        </CardContent>
      )}
    </Card>
  )
}

function TableCard({
  title,
  description,
  kind,
  onExport,
  columns,
  rows,
  emptyText,
}: {
  title: string
  description: string
  kind: ReportKind
  onExport: (kind: ReportKind) => void
  columns: string[]
  rows: ReactNode[][]
  emptyText: string
}) {
  return (
    <Card className="overflow-hidden">
      <CardHeader className="flex-row items-start justify-between gap-3">
        <div>
          <CardTitle>{title}</CardTitle>
          <CardDescription>{description}</CardDescription>
        </div>
        <CardActions onExport={() => onExport(kind)} />
      </CardHeader>
      {rows.length === 0 ? <CardContent className="text-sm text-muted-foreground">{emptyText}</CardContent> : <div className="pb-2"><DataTable columns={columns} rows={rows} /></div>}
    </Card>
  )
}

function LoadingState() {
  return (
    <div className="space-y-5" aria-label="Loading reports">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        {Array.from({ length: 8 }, (_, i) => (
          <Skeleton key={i} className="h-24" />
        ))}
      </div>
      <div className="grid gap-5 xl:grid-cols-[minmax(0,1.7fr)_minmax(0,1fr)]">
        <Skeleton className="h-80" />
        <Skeleton className="h-80" />
      </div>
    </div>
  )
}
