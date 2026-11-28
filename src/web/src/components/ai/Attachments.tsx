import { useState } from 'react'
import { useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { Bar, BarChart, CartesianGrid, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { BarChart3, CreditCard, FileText, Mail, Send, Table2, UserRoundCheck } from 'lucide-react'
import { toast } from 'sonner'
import { createQuoteFromProposal } from '@/api/generated/endpoints/ai/ai'
import { emailPortalInvoice, payPortalInvoice } from '@/api/generated/endpoints/portal/portal'
import { sendQuote } from '@/api/generated/endpoints/quotes/quotes'
import { Legend } from '@/components/reports/charts'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/dialog'
import { Textarea } from '@/components/ui/form'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { formatAmount } from '@/lib/billing'
import { formatCompactMoney, formatDate } from '@/lib/format'
import { niceTicks } from '@/lib/reports'
import { SuggestionCard } from './ChatPanel'

const SERIES_COLORS = ['var(--series-1)', 'var(--series-2)', 'var(--series-3)']

/** Quote Copilot proposal (attachment payload; mirrors the server's QuoteProposal record). */
export interface QuoteProposal {
  dealId: string
  dealName: string
  companyName: string
  priceBookId: string
  title: string
  currency: string
  lines: { productId: string; sku: string; name: string; cadence: string; quantity: number; discountPercent: number; listUnitPrice: number; netAmount: number; firstYearAmount: number }[]
  total: number
  recurringAnnualTotal: number
  oneTimeTotal: number
  maxDiscountPercent: number
  needsApproval: boolean
  approvalReasons: string[]
  blocked: boolean
  blockReasons: string[]
}

export function QuoteProposalCard({ proposal, canSave }: { proposal: QuoteProposal; canSave: boolean }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [saving, setSaving] = useState(false)
  const [saved, setSaved] = useState<{ id: string; number: number } | null>(null)
  const p = proposal
  return (
    <SuggestionCard action="saving">
      <p className="text-sm font-medium">
        {p.companyName} · {p.dealName}
      </p>
      <table className="mt-2 w-full text-xs">
        <thead className="text-left text-muted-foreground">
          <tr>
            <th scope="col" className="py-1 font-medium">Item</th>
            <th scope="col" className="py-1 text-right font-medium">Qty</th>
            <th scope="col" className="py-1 text-right font-medium">Disc.</th>
            <th scope="col" className="py-1 text-right font-medium">First year</th>
          </tr>
        </thead>
        <tbody className="divide-y">
          {p.lines.map((l) => (
            <tr key={l.sku}>
              <td className="py-1">
                {l.name} <span className="text-muted-foreground">({l.cadence})</span>
              </td>
              <td className="py-1 text-right tabular-nums">{l.quantity}</td>
              <td className="py-1 text-right tabular-nums">{l.discountPercent > 0 ? `${l.discountPercent}%` : '—'}</td>
              <td className="py-1 text-right tabular-nums">{formatAmount(l.firstYearAmount, p.currency)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="mt-2 flex justify-between border-t pt-2 text-sm font-semibold">
        <span>Total (first year)</span>
        <span className="tabular-nums">{formatAmount(p.total, p.currency)}</span>
      </p>
      {p.blocked ? (
        <p className="mt-2 rounded bg-destructive/10 px-2 py-1 text-xs text-destructive">Blocked: {p.blockReasons.join(' ')}</p>
      ) : p.needsApproval ? (
        <p className="mt-2 rounded bg-warning/15 px-2 py-1 text-xs">Needs approval when submitted — {p.approvalReasons.join('; ')}</p>
      ) : (
        <p className="mt-2 text-xs text-muted-foreground">Within guardrails — no approval needed.</p>
      )}
      {canSave && saved && (
        <Button size="sm" variant="outline" className="mt-3 w-full" onClick={() => void navigate({ to: '/quotes/$quoteId', params: { quoteId: saved.id } })}>
          <FileText aria-hidden /> Saved as Q-{saved.number} — open it
        </Button>
      )}
      {canSave && !saved && (
        <Button
          size="sm"
          className="mt-3 w-full"
          loading={saving}
          onClick={async () => {
            setSaving(true)
            try {
              const quote = await createQuoteFromProposal({
                dealId: p.dealId,
                priceBookId: p.priceBookId,
                title: p.title,
                lines: p.lines.map((l) => ({ productId: l.productId, quantity: l.quantity, discountPercent: l.discountPercent })),
              })
              await invalidateApi(queryClient, '/api/quotes', '/api/deals', '/api/activities')
              setSaved({ id: quote.summary.id, number: quote.summary.number })
              toast.success(`Draft quote created — review it before submitting`)
              void navigate({ to: '/quotes/$quoteId', params: { quoteId: quote.summary.id } })
            } catch (error) {
              toast.error(problemMessage(error))
            } finally {
              setSaving(false)
            }
          }}
        >
          <FileText aria-hidden /> Create draft quote
        </Button>
      )}
    </SuggestionCard>
  )
}

export function EmailDraftCard({ draft }: { draft: { quoteId: string; quoteNumber: string; to: string; subject: string; body: string } }) {
  const queryClient = useQueryClient()
  const [body, setBody] = useState(draft.body)
  const [confirming, setConfirming] = useState(false)
  const [sending, setSending] = useState(false)
  return (
    <SuggestionCard action="sending">
      <p className="text-xs text-muted-foreground">
        To {draft.to} · {draft.quoteNumber}
      </p>
      <p className="mt-1 text-sm font-medium">{draft.subject}</p>
      <label className="sr-only" htmlFor={`draft-${draft.quoteId}`}>
        Email body
      </label>
      <Textarea id={`draft-${draft.quoteId}`} rows={8} className="mt-2 text-sm" value={body} onChange={(e) => setBody(e.target.value)} maxLength={4000} />
      <Button size="sm" className="mt-2 w-full" onClick={() => setConfirming(true)} disabled={!body.trim()}>
        <Send aria-hidden /> Send {draft.quoteNumber} with this note
      </Button>
      <ConfirmDialog
        open={confirming}
        onOpenChange={setConfirming}
        title={`Send ${draft.quoteNumber} to ${draft.to}?`}
        description="The customer receives the quote link with your note. This is a real email."
        confirmLabel="Send quote"
        pending={sending}
        onConfirm={async () => {
          setSending(true)
          try {
            await sendQuote(draft.quoteId, { coverNote: body.trim() })
            await invalidateApi(queryClient, '/api/quotes', '/api/deals', '/api/activities')
            toast.success(`${draft.quoteNumber} sent with your note`)
            setConfirming(false)
          } catch (error) {
            toast.error(problemMessage(error))
          } finally {
            setSending(false)
          }
        }}
      />
    </SuggestionCard>
  )
}

interface ReportPayload {
  table: { kind: string; title: string; currency: string; columns: { key: string; label: string; type: string }[]; rows: unknown[][] }
  chart?: { type: 'line' | 'bar'; xKey: string; series: { key: string; label: string }[]; horizontal: boolean } | null
  filter: { from: string; to: string }
}

function formatCell(value: unknown, type: string, currency: string) {
  if (value === null || value === undefined) return '—'
  if (type === 'Money') return formatAmount(Number(value), currency)
  if (type === 'Percent') return `${value}%`
  if (type === 'Month') return formatDate(`${value}-01`, { month: 'short', year: 'numeric' })
  return String(value)
}

/** Data Q&A answer: the report's chart (when it has one) with a table view. */
export function ReportAnswerCard({ answer }: { answer: ReportPayload }) {
  const { table, chart } = answer
  const [view, setView] = useState<'chart' | 'table'>(chart ? 'chart' : 'table')
  const rows = table.rows.map((r) => Object.fromEntries(table.columns.map((c, i) => [c.key, r[i]])))
  const max = chart ? Math.max(0, ...rows.flatMap((r) => chart.series.map((s) => Number(r[s.key] ?? 0)))) : 0
  const ticks = niceTicks(max)
  const isMoney = chart ? table.columns.find((c) => c.key === chart.series[0]?.key)?.type === 'Money' : false
  const fmt = (v: number) => (isMoney ? formatCompactMoney(v, table.currency) : String(v))
  const xFmt = (v: string) => (chart?.xKey === 'month' ? formatDate(`${v}-01`, { month: 'short' }) : v)

  return (
    <div className="mt-2 rounded-lg border bg-background p-3">
      <div className="flex items-start justify-between gap-2">
        <div>
          <p className="text-sm font-medium">{table.title}</p>
          <p className="text-xs text-muted-foreground">
            {formatDate(answer.filter.from)} – {formatDate(answer.filter.to)}
          </p>
        </div>
        {chart && (
          <Button variant="ghost" size="sm" onClick={() => setView(view === 'chart' ? 'table' : 'chart')} aria-label={view === 'chart' ? 'Show as table' : 'Show as chart'}>
            {view === 'chart' ? <Table2 aria-hidden /> : <BarChart3 aria-hidden />}
          </Button>
        )}
      </div>
      {view === 'chart' && chart ? (
        <div className="mt-2 space-y-2">
          {chart.series.length > 1 && <Legend items={chart.series.map((s, i) => ({ label: s.label, color: SERIES_COLORS[i] }))} />}
          <div style={{ height: chart.horizontal ? Math.max(140, rows.length * 30) : 200 }} role="img" aria-label={`${table.title} chart; table view available`}>
            <ResponsiveContainer width="100%" height="100%">
              {chart.type === 'line' ? (
                <LineChart data={rows} margin={{ top: 8, right: 8, bottom: 0, left: 0 }}>
                  <CartesianGrid vertical={false} stroke="var(--chart-grid)" />
                  <XAxis dataKey={chart.xKey} tickFormatter={xFmt} tick={{ fontSize: 11, fill: 'var(--muted-foreground)' }} axisLine={false} tickLine={false} />
                  <YAxis ticks={ticks} domain={[0, ticks.at(-1)!]} tickFormatter={fmt} tick={{ fontSize: 11, fill: 'var(--muted-foreground)' }} axisLine={false} tickLine={false} width={48} />
                  <Tooltip formatter={(v) => fmt(Number(v))} labelFormatter={(l) => xFmt(String(l))} contentStyle={{ background: 'var(--card)', border: '1px solid var(--border)', fontSize: 12 }} />
                  {chart.series.map((s, i) => (
                    <Line key={s.key} type="monotone" dataKey={s.key} name={s.label} stroke={SERIES_COLORS[i]} strokeWidth={2} dot={false} activeDot={{ r: 4, stroke: 'var(--card)', strokeWidth: 2 }} isAnimationActive={false} />
                  ))}
                </LineChart>
              ) : (
                <BarChart data={rows} layout={chart.horizontal ? 'vertical' : 'horizontal'} barGap={2} margin={{ top: 8, right: 8, bottom: 0, left: 0 }}>
                  <CartesianGrid vertical={chart.horizontal} horizontal={!chart.horizontal} stroke="var(--chart-grid)" />
                  {chart.horizontal ? (
                    <>
                      <XAxis type="number" ticks={ticks} domain={[0, ticks.at(-1)!]} tickFormatter={fmt} tick={{ fontSize: 11, fill: 'var(--muted-foreground)' }} axisLine={false} tickLine={false} />
                      <YAxis type="category" dataKey={chart.xKey} tick={{ fontSize: 11, fill: 'var(--muted-foreground)' }} axisLine={false} tickLine={false} width={110} />
                    </>
                  ) : (
                    <>
                      <XAxis dataKey={chart.xKey} tickFormatter={xFmt} tick={{ fontSize: 11, fill: 'var(--muted-foreground)' }} axisLine={false} tickLine={false} />
                      <YAxis ticks={ticks} domain={[0, ticks.at(-1)!]} tickFormatter={fmt} tick={{ fontSize: 11, fill: 'var(--muted-foreground)' }} axisLine={false} tickLine={false} width={48} />
                    </>
                  )}
                  <Tooltip cursor={{ fill: 'var(--muted)', opacity: 0.6 }} formatter={(v) => fmt(Number(v))} labelFormatter={(l) => xFmt(String(l))} contentStyle={{ background: 'var(--card)', border: '1px solid var(--border)', fontSize: 12 }} />
                  {chart.series.map((s, i) => (
                    <Bar key={s.key} dataKey={s.key} name={s.label} fill={SERIES_COLORS[i]} radius={chart.horizontal ? [0, 4, 4, 0] : [4, 4, 0, 0]} maxBarSize={20} isAnimationActive={false} />
                  ))}
                </BarChart>
              )}
            </ResponsiveContainer>
          </div>
        </div>
      ) : (
        <div className="mt-2 max-h-72 overflow-auto">
          <table className="w-full text-xs">
            <thead className="sticky top-0 bg-background text-left text-muted-foreground">
              <tr>
                {table.columns.map((c, i) => (
                  <th key={c.key} scope="col" className={i > 0 ? 'py-1 pl-2 text-right font-medium' : 'py-1 font-medium'}>
                    {c.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody className="divide-y">
              {table.rows.map((row, r) => (
                <tr key={r}>
                  {row.map((cell, i) => (
                    <td key={i} className={i > 0 ? 'py-1 pl-2 text-right tabular-nums' : 'py-1'}>
                      {formatCell(cell, table.columns[i]?.type ?? 'Text', table.currency)}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}

export function EscalationCard({ repName }: { repName: string }) {
  return (
    <p className="mt-2 flex items-center gap-2 rounded-lg border bg-muted/40 px-3 py-2 text-xs">
      <UserRoundCheck className="size-4 text-primary" aria-hidden /> Passed to {repName}, who will follow up by email.
    </p>
  )
}

export function PaymentProposalCard({ proposal }: { proposal: { invoiceId: string; invoiceNumber: string; amount: number; currency: string; dueDate: string } }) {
  const [paying, setPaying] = useState(false)
  return (
    <SuggestionCard action="paying">
      <p className="text-sm">
        {proposal.invoiceNumber} · due {formatDate(proposal.dueDate)}
      </p>
      <Button
        size="sm"
        className="mt-2 w-full"
        loading={paying}
        onClick={async () => {
          setPaying(true)
          try {
            const { url } = await payPortalInvoice(proposal.invoiceId)
            window.location.assign(url)
          } catch (error) {
            toast.error(problemMessage(error))
            setPaying(false)
          }
        }}
      >
        <CreditCard aria-hidden /> Pay {formatAmount(proposal.amount, proposal.currency)}
      </Button>
    </SuggestionCard>
  )
}

export function EmailInvoiceCard({ proposal }: { proposal: { invoiceId: string; invoiceNumber: string } }) {
  const [state, setState] = useState<'idle' | 'sending' | 'sent'>('idle')
  return (
    <SuggestionCard action="sending">
      <Button
        size="sm"
        variant="outline"
        className="w-full"
        disabled={state === 'sent'}
        loading={state === 'sending'}
        onClick={async () => {
          setState('sending')
          try {
            await emailPortalInvoice(proposal.invoiceId)
            setState('sent')
            toast.success(`${proposal.invoiceNumber} is on its way to your inbox`)
          } catch (error) {
            toast.error(problemMessage(error))
            setState('idle')
          }
        }}
      >
        <Mail aria-hidden /> {state === 'sent' ? 'Sent' : `Email ${proposal.invoiceNumber} to me`}
      </Button>
    </SuggestionCard>
  )
}
