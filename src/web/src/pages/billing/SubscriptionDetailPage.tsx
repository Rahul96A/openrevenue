import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, CalendarX2, RotateCcw, SlidersHorizontal } from 'lucide-react'
import { toast } from 'sonner'
import {
  cancelSubscription,
  changeSubscriptionQuantity,
  getGetSubscriptionQueryKey,
  previewSubscriptionChange,
  reactivateSubscription,
  useGetSubscription,
} from '@/api/generated/endpoints/subscriptions/subscriptions'
import type { SubscriptionDetailDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { InvoiceStatusBadge } from '@/components/billing/InvoiceDocument'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select } from '@/components/ui/form'
import { Badge, Card, CardContent, CardHeader, CardTitle, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { CHANGE_KIND_LABEL, CYCLE_LABEL, CYCLE_UNIT, formatAmount, invoiceNumber, SUBSCRIPTION_STATUS_META, subscriptionNumber } from '@/lib/billing'
import { contractNumber } from '@/lib/cpq'
import { formatDate } from '@/lib/format'
import { useDebounced } from '@/lib/hooks'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { DetailSkeleton, Stat } from '@/pages/crm/CompanyDetailPage'
import { ReasonForm } from './InvoiceDetailPage'

export function SubscriptionDetailPage({ subscriptionId }: { subscriptionId: string }) {
  const queryClient = useQueryClient()
  const query = useGetSubscription(subscriptionId)
  const [dialog, setDialog] = useState<'change' | 'cancel' | null>(null)
  const [reactivating, setReactivating] = useState(false)

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this subscription." onRetry={() => void query.refetch()} />
  if (query.isPending) return <DetailSkeleton />

  const sub = query.data
  const s = sub.summary
  const apply = async (result: SubscriptionDetailDto, message: string) => {
    queryClient.setQueryData(getGetSubscriptionQueryKey(subscriptionId), result)
    await invalidateApi(queryClient, '/api/subscriptions', '/api/invoices', '/api/activities')
    toast.success(message)
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/subscriptions" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Subscriptions
      </Link>

      <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <Badge tone={SUBSCRIPTION_STATUS_META[s.status].tone}>{SUBSCRIPTION_STATUS_META[s.status].label}</Badge>
          <h1 className="mt-1 text-2xl font-semibold tracking-tight">
            <span className="font-mono">{subscriptionNumber(s.number)}</span> · {s.companyName}
          </h1>
          <p className="mt-1 text-sm text-muted-foreground">
            <Link to="/companies/$companyId" params={{ companyId: s.companyId }} className="text-primary hover:underline">
              Company
            </Link>
            {s.contractId && sub.contractNumber && (
              <>
                {' · '}
                <Link to="/contracts/$contractId" params={{ contractId: s.contractId }} className="text-primary hover:underline">
                  {contractNumber(sub.contractNumber)}
                </Link>
              </>
            )}
            {sub.contactName && ` · Billing contact ${sub.contactName}`}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          {sub.actions.canChange && (
            <Button onClick={() => setDialog('change')}>
              <SlidersHorizontal aria-hidden /> Change quantity
            </Button>
          )}
          {sub.actions.canCancel && (
            <Button variant="outline" onClick={() => setDialog('cancel')}>
              <CalendarX2 aria-hidden /> Cancel
            </Button>
          )}
          {sub.actions.canReactivate && (
            <Button
              variant="outline"
              loading={reactivating}
              onClick={async () => {
                setReactivating(true)
                try {
                  await apply(await reactivateSubscription(subscriptionId), 'Cancellation withdrawn')
                } catch (error) {
                  toast.error(problemMessage(error))
                } finally {
                  setReactivating(false)
                }
              }}
            >
              <RotateCcw aria-hidden /> Keep subscription
            </Button>
          )}
        </div>
      </div>

      {s.status === 'Canceling' && (
        <p role="status" className="rounded-lg border border-warning/40 bg-warning/10 px-4 py-3 text-sm">
          Cancels at the end of the paid period on <strong>{formatDate(s.currentPeriodEnd)}</strong>. Reason: {sub.cancelReason}
        </p>
      )}

      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        <Stat label="MRR" value={formatAmount(s.mrr, s.currency)} />
        <Stat label={`Per ${CYCLE_UNIT[s.billingCycle]}`} value={formatAmount(s.amountPerCycle, s.currency)} />
        <Stat label="Current period" value={sub.currentPeriodStart ? `${formatDate(sub.currentPeriodStart, { month: 'short', day: 'numeric' })} – ${formatDate(s.currentPeriodEnd, { month: 'short', day: 'numeric', year: 'numeric' })}` : 'Not billed yet'} />
        <Stat label="Next invoice" value={s.status === 'Active' ? formatDate(s.nextBillingDate) : '—'} />
      </dl>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,1.5fr)_minmax(0,1fr)]">
        <Card className="overflow-hidden">
          <CardHeader>
            <CardTitle>Items · {CYCLE_LABEL[s.billingCycle]} billing</CardTitle>
          </CardHeader>
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-y bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-5 py-2 font-medium">Item</th>
                  <th scope="col" className="px-3 py-2 text-right font-medium">Qty</th>
                  <th scope="col" className="px-3 py-2 text-right font-medium">Unit / {CYCLE_UNIT[s.billingCycle]}</th>
                  <th scope="col" className="px-5 py-2 text-right font-medium">Amount</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {sub.items.map((item) => (
                  <tr key={item.id}>
                    <td className="px-5 py-2.5">
                      <p className="font-medium">{item.name}</p>
                      <p className="text-xs text-muted-foreground">
                        {item.sku} · {item.isRecurring ? 'Recurring' : item.billedAt ? `One-time, billed ${formatDate(item.billedAt)}` : 'One-time, on the next invoice'}
                      </p>
                    </td>
                    <td className="px-3 py-2.5 text-right tabular-nums">{item.quantity}</td>
                    <td className="px-3 py-2.5 text-right tabular-nums">{item.isRecurring ? formatAmount(item.unitPrice, s.currency) : '—'}</td>
                    <td className="px-5 py-2.5 text-right font-medium tabular-nums">{formatAmount(item.amount, s.currency)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>History</CardTitle>
          </CardHeader>
          <CardContent>
            <ol className="space-y-3 text-sm">
              {sub.changes.map((c) => (
                <li key={c.id} className="border-l-2 border-primary/30 pl-3">
                  <p className="font-medium">{CHANGE_KIND_LABEL[c.kind]}</p>
                  <p className="text-muted-foreground">{c.description}</p>
                  <p className="text-xs text-muted-foreground">
                    {formatDate(c.effectiveDate)} · {c.actorName}
                    {c.prorationAmount !== 0 && ` · ${c.prorationAmount > 0 ? 'charged' : 'credited'} ${formatAmount(Math.abs(c.prorationAmount), s.currency)}`}
                  </p>
                </li>
              ))}
            </ol>
          </CardContent>
        </Card>
      </div>

      <Card className="overflow-hidden">
        <CardHeader>
          <CardTitle>Invoices</CardTitle>
        </CardHeader>
        {sub.invoices.length === 0 ? (
          <CardContent className="text-sm text-muted-foreground">The first invoice is issued by the next billing run.</CardContent>
        ) : (
          <ul className="divide-y border-t text-sm">
            {sub.invoices.map((inv) => (
              <li key={inv.id} className="flex flex-wrap items-center justify-between gap-3 px-5 py-2.5">
                <div className="flex items-center gap-3">
                  <Link to="/invoices/$invoiceId" params={{ invoiceId: inv.id }} className="font-mono font-medium hover:underline">
                    {invoiceNumber(inv.number)}
                  </Link>
                  <InvoiceStatusBadge status={inv.status} daysOverdue={inv.daysOverdue} />
                </div>
                <span className="text-muted-foreground">Issued {formatDate(inv.issueDate)}</span>
                <span className="tabular-nums">{formatAmount(inv.total, inv.currency)}</span>
              </li>
            ))}
          </ul>
        )}
      </Card>

      <Dialog open={dialog !== null} onOpenChange={(open) => !open && setDialog(null)}>
        {dialog === 'change' && (
          <DialogContent title="Change quantity" description="Upgrades are charged now for the rest of the period; downgrades are credited on the next invoice.">
            <ChangeForm subscription={sub} onDone={() => setDialog(null)} onApplied={(result, message) => apply(result, message)} />
          </DialogContent>
        )}
        {dialog === 'cancel' && (
          <DialogContent title={`Cancel ${subscriptionNumber(s.number)}?`} description={`Service continues until ${formatDate(s.currentPeriodEnd)} (already paid). No further invoices are issued. You can undo this until then.`}>
            <ReasonForm label="Reason" submitLabel="Cancel at period end" destructive onDone={() => setDialog(null)} onSave={async (reason) => apply(await cancelSubscription(subscriptionId, { reason }), 'Subscription will cancel at period end')} />
          </DialogContent>
        )}
      </Dialog>
    </div>
  )
}

function ChangeForm({ subscription, onDone, onApplied }: { subscription: SubscriptionDetailDto; onDone: () => void; onApplied: (result: SubscriptionDetailDto, message: string) => Promise<void> }) {
  const recurring = subscription.items.filter((i) => i.isRecurring)
  const [itemId, setItemId] = useState(recurring[0]?.id ?? '')
  const item = recurring.find((i) => i.id === itemId)
  const [quantity, setQuantity] = useState(String(item?.quantity ?? 1))
  const debounced = useDebounced(quantity, 250)
  const [saving, setSaving] = useState(false)
  const newQuantity = Number(debounced)
  const currency = subscription.summary.currency
  const changed = !!item && Number.isInteger(newQuantity) && newQuantity >= 1 && newQuantity !== item.quantity
  const previewQuery = useQuery({
    queryKey: ['proration-preview', subscription.summary.id, itemId, newQuantity],
    queryFn: () => previewSubscriptionChange(subscription.summary.id, { itemId, newQuantity }),
    enabled: changed,
    retry: false,
    staleTime: 30_000,
  })
  const preview = changed ? (previewQuery.data ?? null) : null
  const previewError = changed && previewQuery.isError ? problemMessage(previewQuery.error) : null

  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        if (!preview) return
        setSaving(true)
        try {
          const result = await changeSubscriptionQuantity(subscription.summary.id, { itemId, newQuantity: preview.newQuantity })
          await onApplied(result, preview.prorationAmount > 0 ? `Proration invoice issued for ${formatAmount(preview.prorationAmount, currency)}` : preview.prorationAmount < 0 ? `Credit of ${formatAmount(-preview.prorationAmount, currency)} added for the next invoice` : 'Quantity updated')
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <div className="grid gap-4 sm:grid-cols-[1fr_8rem]">
        <Field label="Item" htmlFor="ch-item">
          <Select
            id="ch-item"
            value={itemId}
            onChange={(e) => {
              setItemId(e.target.value)
              setQuantity(String(recurring.find((i) => i.id === e.target.value)?.quantity ?? 1))
            }}
          >
            {recurring.map((i) => (
              <option key={i.id} value={i.id}>
                {i.name} (now {i.quantity})
              </option>
            ))}
          </Select>
        </Field>
        <Field label="New quantity" htmlFor="ch-qty">
          <Input id="ch-qty" inputMode="numeric" value={quantity} onChange={(e) => setQuantity(e.target.value.replace(/\D/g, ''))} autoFocus />
        </Field>
      </div>

      <div aria-live="polite" className="min-h-24 rounded-lg border bg-muted/30 p-4 text-sm">
        {previewError ? (
          <p className="text-destructive">{previewError}</p>
        ) : preview ? (
          <dl className="grid grid-cols-[1fr_auto] gap-x-6 gap-y-1.5">
            <dt className="text-muted-foreground">Per {CYCLE_UNIT[subscription.summary.billingCycle]}</dt>
            <dd className="text-right tabular-nums">
              {formatAmount(preview.oldAmountPerCycle, currency)} → {formatAmount(preview.newAmountPerCycle, currency)}
            </dd>
            <dt className="text-muted-foreground">Remaining in period</dt>
            <dd className="text-right tabular-nums">
              {preview.remainingDays} of {preview.totalDays} days (to {formatDate(preview.periodEnd)})
            </dd>
            <dt className="font-medium">{preview.prorationAmount >= 0 ? 'Charged now' : 'Credited next invoice'}</dt>
            <dd className="text-right font-semibold tabular-nums">{formatAmount(Math.abs(preview.prorationAmount), currency)}</dd>
            <dd className="col-span-2 text-xs text-muted-foreground">{preview.outcome}. Tax is added on the proration invoice where applicable.</dd>
          </dl>
        ) : item && Number(quantity) !== item.quantity && quantity !== '' ? (
          <Skeleton className="h-16 w-full" />
        ) : (
          <p className="text-muted-foreground">Enter a new quantity to see the proration.</p>
        )}
      </div>

      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" disabled={!preview} loading={saving}>
          Apply change
        </Button>
      </DialogFooter>
    </form>
  )
}
