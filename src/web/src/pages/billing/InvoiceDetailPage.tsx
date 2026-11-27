import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Ban, Banknote, Download, Link2, Mail, ReceiptText } from 'lucide-react'
import { toast } from 'sonner'
import {
  createPaymentLink,
  getGetInvoiceQueryKey,
  issueCreditNote,
  recordInvoicePayment,
  sendInvoice,
  useGetInvoice,
  voidInvoice,
} from '@/api/generated/endpoints/invoices/invoices'
import type { InvoiceDetailDto, PaymentMethod } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { InvoiceLinesCard, InvoiceStatusBadge, PaymentsCard } from '@/components/billing/InvoiceDocument'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select, Textarea } from '@/components/ui/form'
import { Card, CardContent, CardHeader, CardTitle, ErrorState, Input } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { formatAmount, invoiceNumber, PAYMENT_METHOD_LABEL, subscriptionNumber } from '@/lib/billing'
import { formatDate, formatDateTime } from '@/lib/format'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { DetailSkeleton, Row, Stat } from '@/pages/crm/CompanyDetailPage'

type DialogKind = 'payment' | 'credit' | 'void' | null

export function InvoiceDetailPage({ invoiceId }: { invoiceId: string }) {
  const queryClient = useQueryClient()
  const query = useGetInvoice(invoiceId)
  const [dialog, setDialog] = useState<DialogKind>(null)
  const [busy, setBusy] = useState<'pdf' | 'link' | 'send' | null>(null)

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this invoice." onRetry={() => void query.refetch()} />
  if (query.isPending) return <DetailSkeleton />

  const inv = query.data
  const s = inv.summary
  const number = invoiceNumber(s.number)

  const apply = async (result: InvoiceDetailDto, message: string) => {
    queryClient.setQueryData(getGetInvoiceQueryKey(invoiceId), result)
    await invalidateApi(queryClient, '/api/invoices', '/api/subscriptions', '/api/activities')
    toast.success(message)
  }

  const act = async (kind: 'pdf' | 'link' | 'send', work: () => Promise<void>) => {
    setBusy(kind)
    try {
      await work()
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setBusy(null)
    }
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/invoices" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Invoices
      </Link>

      <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
            <InvoiceStatusBadge status={s.status} daysOverdue={s.daysOverdue} />
            {inv.sentAt && <span>Emailed {formatDateTime(inv.sentAt)}</span>}
          </div>
          <h1 className="mt-1 font-mono text-2xl font-semibold tracking-tight">{number}</h1>
          <p className="mt-1 text-sm text-muted-foreground">
            <Link to="/companies/$companyId" params={{ companyId: s.companyId }} className="text-primary hover:underline">
              {s.companyName}
            </Link>
            {s.subscriptionId && inv.subscriptionNumber && (
              <>
                {' · '}
                <Link to="/subscriptions/$subscriptionId" params={{ subscriptionId: s.subscriptionId }} className="text-primary hover:underline">
                  {subscriptionNumber(inv.subscriptionNumber)}
                </Link>
              </>
            )}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Button variant="outline" loading={busy === 'pdf'} onClick={() => void act('pdf', () => apiDownload(`/api/invoices/${invoiceId}/pdf`, `${number}.pdf`))}>
            <Download aria-hidden /> PDF
          </Button>
          {inv.actions.canRecordPayment && (
            <Button variant="outline" loading={busy === 'send'} onClick={() => void act('send', async () => apply(await sendInvoice(invoiceId), `${number} emailed to ${inv.contactEmail ?? 'the billing contact'}`))}>
              <Mail aria-hidden /> Email invoice
            </Button>
          )}
          {inv.actions.canCreateLink && (
            <Button
              variant="outline"
              loading={busy === 'link'}
              onClick={() =>
                void act('link', async () => {
                  const link = await createPaymentLink(invoiceId)
                  await navigator.clipboard?.writeText(link.url).catch(() => undefined)
                  await query.refetch()
                  toast.success('Payment link created and copied', { description: link.url })
                })
              }
            >
              <Link2 aria-hidden /> Payment link
            </Button>
          )}
          {inv.actions.canRecordPayment && (
            <Button onClick={() => setDialog('payment')}>
              <Banknote aria-hidden /> Record payment
            </Button>
          )}
          {inv.actions.canCredit && (
            <Button variant="outline" onClick={() => setDialog('credit')}>
              <ReceiptText aria-hidden /> Credit note
            </Button>
          )}
          {inv.actions.canVoid && (
            <Button variant="outline" onClick={() => setDialog('void')}>
              <Ban aria-hidden /> Void
            </Button>
          )}
        </div>
      </div>

      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        <Stat label="Total" value={formatAmount(s.total, s.currency)} />
        <Stat label="Amount due" value={formatAmount(s.amountDue, s.currency)} />
        <Stat label="Issued" value={formatDate(s.issueDate)} />
        <Stat label="Due" value={formatDate(s.dueDate)} />
      </dl>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)]">
        <InvoiceLinesCard invoice={inv} />
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Billing details</CardTitle>
            </CardHeader>
            <CardContent>
              <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2 text-sm">
                <Row label="Bill to" value={s.companyName} />
                <Row label="Contact" value={inv.contactName ? `${inv.contactName}${inv.contactEmail ? ` · ${inv.contactEmail}` : ''}` : null} />
                <Row label="Paid" value={inv.paidAt ? formatDateTime(inv.paidAt) : null} />
                {inv.voidedAt && <Row label="Voided" value={`${formatDate(inv.voidedAt)} — ${inv.voidReason ?? ''}`} />}
              </dl>
            </CardContent>
          </Card>
          <PaymentsCard invoice={inv} />
        </div>
      </div>

      <Dialog open={dialog !== null} onOpenChange={(open) => !open && setDialog(null)}>
        {dialog === 'payment' && (
          <DialogContent title={`Record a payment for ${number}`} description={`Balance ${formatAmount(s.amountDue, s.currency)}. Use this for bank transfers, ACH and checks; card payments are recorded automatically.`}>
            <PaymentForm invoice={inv} onDone={() => setDialog(null)} onSave={async (input) => apply(await recordInvoicePayment(invoiceId, input), 'Payment recorded')} />
          </DialogContent>
        )}
        {dialog === 'credit' && (
          <DialogContent title={`Credit note for ${number}`} description="Reduces what the customer owes on this invoice. Shown on the invoice and in the portal.">
            <CreditForm invoice={inv} onDone={() => setDialog(null)} onSave={async (amount, reason) => apply(await issueCreditNote(invoiceId, { amount, reason }), 'Credit note issued')} />
          </DialogContent>
        )}
        {dialog === 'void' && (
          <DialogContent title={`Void ${number}?`} description="The invoice stays on record with a zero balance. Use a credit note instead if anything was paid.">
            <ReasonForm label="Reason" submitLabel="Void invoice" destructive onDone={() => setDialog(null)} onSave={async (reason) => apply(await voidInvoice(invoiceId, { reason }), 'Invoice voided')} />
          </DialogContent>
        )}
      </Dialog>
    </div>
  )
}

const todayIso = () => new Date().toLocaleDateString('en-CA')

function PaymentForm({
  invoice,
  onDone,
  onSave,
}: {
  invoice: InvoiceDetailDto
  onDone: () => void
  onSave: (input: { amount: number; method: PaymentMethod; receivedOn: string; reference: string | null; notes: string | null }) => Promise<void>
}) {
  const [amount, setAmount] = useState(invoice.summary.amountDue.toFixed(2))
  const [method, setMethod] = useState<PaymentMethod>('BankTransfer')
  const [receivedOn, setReceivedOn] = useState(todayIso())
  const [reference, setReference] = useState('')
  const [saving, setSaving] = useState(false)
  const value = Number(amount)
  const invalid = !Number.isFinite(value) || value <= 0 || value > invoice.summary.amountDue
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave({ amount: value, method, receivedOn, reference: reference.trim() || null, notes: null })
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label={`Amount (${invoice.summary.currency})`} htmlFor="p-amount" error={amount && invalid ? `Between 0.01 and ${invoice.summary.amountDue.toFixed(2)}` : undefined}>
          <Input id="p-amount" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value.replace(/[^\d.]/g, ''))} aria-invalid={invalid || undefined} autoFocus />
        </Field>
        <Field label="Method" htmlFor="p-method">
          <Select id="p-method" value={method} onChange={(e) => setMethod(e.target.value as PaymentMethod)}>
            {Object.entries(PAYMENT_METHOD_LABEL).map(([value, label]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Received on" htmlFor="p-date">
          <Input id="p-date" type="date" max={todayIso()} value={receivedOn} onChange={(e) => setReceivedOn(e.target.value)} />
        </Field>
        <Field label="Reference" htmlFor="p-ref" hint="Remittance or check number">
          <Input id="p-ref" maxLength={100} value={reference} onChange={(e) => setReference(e.target.value)} />
        </Field>
      </div>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" disabled={invalid} loading={saving}>
          Record payment
        </Button>
      </DialogFooter>
    </form>
  )
}

function CreditForm({ invoice, onDone, onSave }: { invoice: InvoiceDetailDto; onDone: () => void; onSave: (amount: number, reason: string) => Promise<void> }) {
  const [amount, setAmount] = useState('')
  const [reason, setReason] = useState('')
  const [saving, setSaving] = useState(false)
  const value = Number(amount)
  const invalid = !Number.isFinite(value) || value <= 0 || value > invoice.summary.amountDue
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave(value, reason.trim())
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <Field label={`Amount (${invoice.summary.currency})`} htmlFor="cn-amount" hint={`At most ${formatAmount(invoice.summary.amountDue, invoice.summary.currency)}`}>
        <Input id="cn-amount" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value.replace(/[^\d.]/g, ''))} autoFocus />
      </Field>
      <Field label="Reason" htmlFor="cn-reason">
        <Textarea id="cn-reason" rows={2} maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" disabled={invalid || reason.trim() === ''} loading={saving}>
          Issue credit note
        </Button>
      </DialogFooter>
    </form>
  )
}

export function ReasonForm({
  label,
  submitLabel,
  destructive,
  onDone,
  onSave,
}: {
  label: string
  submitLabel: string
  destructive?: boolean
  onDone: () => void
  onSave: (reason: string) => Promise<void>
}) {
  const [reason, setReason] = useState('')
  const [saving, setSaving] = useState(false)
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave(reason.trim())
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <Field label={label} htmlFor="reason">
        <Textarea id="reason" rows={3} maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} autoFocus />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" variant={destructive ? 'destructive' : 'default'} disabled={reason.trim() === ''} loading={saving}>
          {submitLabel}
        </Button>
      </DialogFooter>
    </form>
  )
}
