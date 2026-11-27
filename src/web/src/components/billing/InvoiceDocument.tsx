import type { InvoiceDetailDto } from '@/api/generated/model'
import { Badge, Card, CardContent, CardHeader, CardTitle } from '@/components/ui/primitives'
import { CREDIT_STATUS_LABEL, creditNoteNumber, formatAmount, INVOICE_STATUS_META, LINE_KIND_LABEL, PAYMENT_METHOD_LABEL, PROVIDER_LABEL } from '@/lib/billing'
import { formatDate, formatDateTime } from '@/lib/format'

export function InvoiceStatusBadge({ status, daysOverdue }: { status: InvoiceDetailDto['summary']['status']; daysOverdue?: number }) {
  const meta = INVOICE_STATUS_META[status]
  return (
    <Badge tone={meta.tone}>
      {meta.label}
      {status === 'Overdue' && daysOverdue ? ` · ${daysOverdue}d` : ''}
    </Badge>
  )
}

/** Line items and totals, laid out like the PDF. */
export function InvoiceLinesCard({ invoice }: { invoice: InvoiceDetailDto }) {
  const s = invoice.summary
  return (
    <Card className="overflow-hidden">
      <CardHeader>
        <CardTitle>Line items</CardTitle>
        {invoice.periodStart && (
          <p className="text-sm text-muted-foreground">
            Service period {formatDate(invoice.periodStart)} – {formatDate(invoice.periodEnd)}
          </p>
        )}
      </CardHeader>
      <div className="overflow-x-auto">
        <table className="w-full text-sm">
          <thead className="border-y bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
            <tr>
              <th scope="col" className="px-5 py-2 font-medium">Description</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Qty</th>
              <th scope="col" className="hidden px-3 py-2 text-right font-medium sm:table-cell">Unit price</th>
              <th scope="col" className="px-5 py-2 text-right font-medium">Amount</th>
            </tr>
          </thead>
          <tbody className="divide-y">
            {invoice.lines.map((line) => (
              <tr key={line.id}>
                <td className="px-5 py-2.5">
                  <p>{line.description}</p>
                  <p className="text-xs text-muted-foreground">{LINE_KIND_LABEL[line.kind]}</p>
                </td>
                <td className="px-3 py-2.5 text-right tabular-nums">{line.quantity}</td>
                <td className="hidden px-3 py-2.5 text-right tabular-nums sm:table-cell">{formatAmount(line.unitPrice, s.currency)}</td>
                <td className="px-5 py-2.5 text-right font-medium tabular-nums">{formatAmount(line.amount, s.currency)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <CardContent className="pt-4">
        <dl className="ml-auto grid max-w-xs grid-cols-[1fr_auto] gap-x-6 gap-y-1.5 text-sm">
          <dt className="text-muted-foreground">Subtotal</dt>
          <dd className="text-right tabular-nums">{formatAmount(invoice.subtotal, s.currency)}</dd>
          {invoice.taxName && (
            <>
              <dt className="text-muted-foreground">
                {invoice.taxName} ({invoice.taxRatePercent}%{invoice.taxInclusive ? ', included' : ''})
              </dt>
              <dd className="text-right tabular-nums">{formatAmount(invoice.taxTotal, s.currency)}</dd>
            </>
          )}
          <dt className="font-medium">Total</dt>
          <dd className="text-right font-medium tabular-nums">{formatAmount(s.total, s.currency)}</dd>
          {invoice.creditApplied > 0 && (
            <>
              <dt className="text-muted-foreground">Credits applied</dt>
              <dd className="text-right tabular-nums">−{formatAmount(invoice.creditApplied, s.currency)}</dd>
            </>
          )}
          {invoice.amountPaid > 0 && (
            <>
              <dt className="text-muted-foreground">Payments</dt>
              <dd className="text-right tabular-nums">−{formatAmount(invoice.amountPaid, s.currency)}</dd>
            </>
          )}
          <dt className="border-t pt-1.5 font-semibold">Amount due</dt>
          <dd className="border-t pt-1.5 text-right font-semibold tabular-nums">{formatAmount(s.amountDue, s.currency)}</dd>
        </dl>
      </CardContent>
    </Card>
  )
}

export function PaymentsCard({ invoice, showLinks = true }: { invoice: InvoiceDetailDto; showLinks?: boolean }) {
  const currency = invoice.summary.currency
  const empty = invoice.payments.length === 0 && invoice.creditNotes.length === 0 && (!showLinks || invoice.paymentLinks.length === 0)
  return (
    <Card>
      <CardHeader>
        <CardTitle>Payments & credits</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {empty && <p className="text-muted-foreground">No payments recorded yet.</p>}
        {invoice.payments.length > 0 && (
          <ul className="divide-y rounded-lg border">
            {invoice.payments.map((p) => (
              <li key={p.id} className="flex items-start justify-between gap-3 px-3 py-2">
                <div>
                  <p className="font-medium">
                    {PAYMENT_METHOD_LABEL[p.method]} · {PROVIDER_LABEL[p.provider]}
                  </p>
                  <p className="text-xs text-muted-foreground">
                    {formatDateTime(p.receivedAt)} · {p.recordedByName}
                    {p.reference && ` · ${p.reference}`}
                  </p>
                </div>
                <span className="font-medium tabular-nums text-success">{formatAmount(p.amount, currency)}</span>
              </li>
            ))}
          </ul>
        )}
        {invoice.creditNotes.length > 0 && (
          <ul className="divide-y rounded-lg border">
            {invoice.creditNotes.map((c) => (
              <li key={c.id} className="flex items-start justify-between gap-3 px-3 py-2">
                <div>
                  <p className="font-medium">
                    {creditNoteNumber(c.number)} · {CREDIT_STATUS_LABEL[c.status]}
                  </p>
                  <p className="text-xs text-muted-foreground">
                    {formatDate(c.issuedAt)} · {c.reason}
                  </p>
                </div>
                <span className="tabular-nums">{formatAmount(c.amount, currency)}</span>
              </li>
            ))}
          </ul>
        )}
        {showLinks && invoice.paymentLinks.length > 0 && (
          <div className="space-y-1">
            <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Payment links</p>
            <ul className="space-y-1">
              {invoice.paymentLinks.map((l) => (
                <li key={l.id} className="flex flex-wrap items-center gap-2 text-xs">
                  <Badge tone={l.status === 'Completed' ? 'success' : l.status === 'Active' ? 'primary' : 'neutral'}>{l.status}</Badge>
                  <span>{PROVIDER_LABEL[l.provider]}</span>
                  <span className="tabular-nums">{formatAmount(l.amount, l.currency)}</span>
                  {l.status === 'Active' && (
                    <>
                      <span className="text-muted-foreground">· expires {formatDateTime(l.expiresAt)}</span>
                      <button
                        type="button"
                        className="font-medium text-primary hover:underline"
                        onClick={() => void navigator.clipboard?.writeText(l.url)}
                        title={l.url}
                      >
                        Copy link
                      </button>
                    </>
                  )}
                </li>
              ))}
            </ul>
          </div>
        )}
      </CardContent>
    </Card>
  )
}
