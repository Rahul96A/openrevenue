import type { ReactNode } from 'react'
import { Area, AreaChart, Bar, BarChart, CartesianGrid, LabelList, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { AgingBucketReportDto, PipelineStageDto, RevenueTrendPointDto } from '@/api/generated/model'
import { formatCompactMoney, formatDate } from '@/lib/format'
import { formatAmount } from '@/lib/billing'
import { stageMeta } from '@/lib/crm'
import { niceTicks, SERIES } from '@/lib/reports'

const AXIS = { fontSize: 12, fill: 'var(--muted-foreground)' }
const monthLabel = (month: string) => formatDate(`${month}-01`, { month: 'short' })
const monthLong = (month: string) => formatDate(`${month}-01`, { month: 'long', year: 'numeric' })

function TooltipBox({ title, rows }: { title: string; rows: { label: string; value: string; color?: string }[] }) {
  return (
    <div className="min-w-44 rounded-lg border bg-card px-3 py-2 text-xs shadow-md">
      <p className="mb-1 font-medium">{title}</p>
      <ul className="space-y-0.5">
        {rows.map((r) => (
          <li key={r.label} className="flex items-center justify-between gap-4">
            <span className="flex items-center gap-1.5 text-muted-foreground">
              {r.color && <span className="size-2 rounded-full" style={{ backgroundColor: r.color }} aria-hidden />}
              {r.label}
            </span>
            <span className="font-medium tabular-nums">{r.value}</span>
          </li>
        ))}
      </ul>
    </div>
  )
}

export function Legend({ items }: { items: { label: string; color: string }[] }) {
  return (
    <ul className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground" aria-label="Legend">
      {items.map((i) => (
        <li key={i.label} className="flex items-center gap-1.5">
          <span className="h-2.5 w-2.5 rounded-sm" style={{ backgroundColor: i.color }} aria-hidden />
          {i.label}
        </li>
      ))}
    </ul>
  )
}

function ChartFrame({ label, height = 260, children }: { label: string; height?: number; children: ReactNode }) {
  return (
    <div role="img" aria-label={label} style={{ height }} className="w-full">
      <ResponsiveContainer width="100%" height="100%">
        {children as React.ReactElement}
      </ResponsiveContainer>
    </div>
  )
}

/** Quoted vs billed vs collected per month: grouped columns, one axis, legend + tooltip. */
export function MoneyFlowChart({ data, currency }: { data: RevenueTrendPointDto[]; currency: string }) {
  const keys = ['quoted', 'billed', 'collected'] as const
  const ticks = niceTicks(Math.max(0, ...data.flatMap((d) => keys.map((k) => d[k]))))
  return (
    <ChartFrame label={`Quoted, billed and collected by month, ${monthLong(data[0]?.month ?? '')} to ${monthLong(data.at(-1)?.month ?? '')}. Table view available.`}>
      <BarChart data={data} barGap={2} barCategoryGap="22%" margin={{ top: 8, right: 4, bottom: 0, left: 4 }}>
        <CartesianGrid vertical={false} stroke="var(--chart-grid)" />
        <XAxis dataKey="month" tickFormatter={monthLabel} tick={AXIS} axisLine={false} tickLine={false} interval="preserveStartEnd" />
        <YAxis tickFormatter={(v: number) => formatCompactMoney(v, currency)} tick={AXIS} axisLine={false} tickLine={false} width={56} ticks={ticks} domain={[0, ticks.at(-1)!]} />
        <Tooltip
          cursor={{ fill: 'var(--muted)', opacity: 0.6 }}
          content={(props) =>
            props.active && props.payload?.length ? (
              <TooltipBox
                title={monthLong(String(props.label))}
                rows={keys.map((k) => ({ label: SERIES[k].label, value: formatAmount(Number(props.payload?.find((p) => p.dataKey === k)?.value ?? 0), currency), color: SERIES[k].color }))}
              />
            ) : null
          }
        />
        {keys.map((k) => (
          <Bar key={k} dataKey={k} name={SERIES[k].label} fill={SERIES[k].color} radius={[4, 4, 0, 0]} maxBarSize={24} isAnimationActive={false} />
        ))}
      </BarChart>
    </ChartFrame>
  )
}

/** MRR at each month end (single series: no legend; the card title names it). */
export function MrrChart({ data, currency }: { data: RevenueTrendPointDto[]; currency: string }) {
  const last = data.at(-1)
  const ticks = niceTicks(Math.max(0, ...data.map((d) => d.mrr)))
  return (
    <ChartFrame label={`Monthly recurring revenue by month${last ? `, ending at ${formatAmount(last.mrr, currency)}` : ''}. Table view available.`}>
      <AreaChart data={data} margin={{ top: 16, right: 12, bottom: 0, left: 4 }}>
        <CartesianGrid vertical={false} stroke="var(--chart-grid)" />
        <XAxis dataKey="month" tickFormatter={monthLabel} tick={AXIS} axisLine={false} tickLine={false} interval="preserveStartEnd" />
        <YAxis tickFormatter={(v: number) => formatCompactMoney(v, currency)} tick={AXIS} axisLine={false} tickLine={false} width={56} ticks={ticks} domain={[0, ticks.at(-1)!]} />
        <Tooltip
          cursor={{ stroke: 'var(--muted-foreground)', strokeWidth: 1 }}
          content={(props) => {
            const p = props.active ? (props.payload?.[0]?.payload as RevenueTrendPointDto | undefined) : undefined
            return p ? (
              <TooltipBox
                title={monthLong(p.month)}
                rows={[
                  { label: 'MRR', value: formatAmount(p.mrr, currency), color: 'var(--series-1)' },
                  { label: 'New MRR', value: formatAmount(p.newMrr, currency) },
                  { label: 'Churned MRR', value: formatAmount(p.churnedMrr, currency) },
                ]}
              />
            ) : null
          }}
        />
        <Area
          type="monotone"
          dataKey="mrr"
          stroke="var(--series-1)"
          strokeWidth={2}
          fill="var(--series-1)"
          fillOpacity={0.1}
          dot={false}
          activeDot={{ r: 5, stroke: 'var(--card)', strokeWidth: 2, fill: 'var(--series-1)' }}
          isAnimationActive={false}
        >
          <LabelList
            dataKey="mrr"
            position="top"
            content={(props) => {
              const index = Number(props.index)
              if (index !== data.length - 1) return null // label the endpoint only
              return (
                <text x={Number(props.x)} y={Number(props.y) - 8} textAnchor="end" fontSize={12} fontWeight={600} fill="var(--foreground)">
                  {formatCompactMoney(Number(props.value), currency)}
                </text>
              )
            }}
          />
        </Area>
      </AreaChart>
    </ChartFrame>
  )
}

/** Receivables by days past due (one series, value at each column cap). */
export function AgingChart({ data, currency }: { data: AgingBucketReportDto[]; currency: string }) {
  return (
    <ChartFrame label={`Receivables aging: ${data.map((b) => `${b.label} ${formatAmount(b.amount, currency)}`).join(', ')}`} height={220}>
      <BarChart data={data} margin={{ top: 20, right: 4, bottom: 0, left: 4 }}>
        <CartesianGrid vertical={false} stroke="var(--chart-grid)" />
        <XAxis dataKey="label" tick={AXIS} axisLine={false} tickLine={false} tickFormatter={(l: string) => l.replace(' days', '')} />
        <YAxis hide domain={[0, 'auto']} />
        <Tooltip
          cursor={{ fill: 'var(--muted)', opacity: 0.6 }}
          content={(props) => {
            const b = props.active ? (props.payload?.[0]?.payload as AgingBucketReportDto | undefined) : undefined
            return b ? <TooltipBox title={`${b.label} past due`} rows={[{ label: 'Amount', value: formatAmount(b.amount, currency) }, { label: 'Invoices', value: String(b.count) }]} /> : null
          }}
        />
        <Bar dataKey="amount" fill="var(--series-1)" radius={[4, 4, 0, 0]} maxBarSize={24} isAnimationActive={false}>
          <LabelList dataKey="amount" position="top" formatter={(v: unknown) => formatCompactMoney(Number(v), currency)} style={{ fontSize: 12, fill: 'var(--foreground)' }} />
        </Bar>
      </BarChart>
    </ChartFrame>
  )
}

/** Open pipeline per stage: horizontal bars, value at the tip. */
export function PipelineChart({ data, currency }: { data: PipelineStageDto[]; currency: string }) {
  const rows = data.map((d) => ({ ...d, label: stageMeta(d.stage).label }))
  return (
    <ChartFrame label={`Open pipeline by stage: ${rows.map((r) => `${r.label} ${formatAmount(r.amount, currency)}`).join(', ')}`} height={Math.max(160, rows.length * 44)}>
      <BarChart data={rows} layout="vertical" margin={{ top: 0, right: 64, bottom: 0, left: 0 }}>
        <XAxis type="number" hide domain={[0, 'auto']} />
        <YAxis type="category" dataKey="label" tick={AXIS} axisLine={false} tickLine={false} width={96} />
        <Tooltip
          cursor={{ fill: 'var(--muted)', opacity: 0.6 }}
          content={(props) => {
            const s = props.active ? (props.payload?.[0]?.payload as (typeof rows)[number] | undefined) : undefined
            return s ? (
              <TooltipBox
                title={s.label}
                rows={[
                  { label: 'Deals', value: String(s.count) },
                  { label: 'Amount', value: formatAmount(s.amount, currency) },
                  { label: 'Weighted', value: formatAmount(s.weighted, currency) },
                ]}
              />
            ) : null
          }}
        />
        <Bar dataKey="amount" fill="var(--series-1)" radius={[0, 4, 4, 0]} maxBarSize={24} isAnimationActive={false}>
          <LabelList dataKey="amount" position="right" formatter={(v: unknown) => formatCompactMoney(Number(v), currency)} style={{ fontSize: 12, fill: 'var(--foreground)' }} />
        </Bar>
      </BarChart>
    </ChartFrame>
  )
}
