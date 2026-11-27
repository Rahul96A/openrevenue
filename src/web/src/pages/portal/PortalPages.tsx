import { useEffect, useRef, useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, CreditCard, Download, FileText, Receipt, Repeat } from 'lucide-react'
import { toast } from 'sonner'
import { payPortalInvoice, useGetPortalInvoice, useGetPortalSummary, useListPortalInvoices } from '@/api/generated/endpoints/portal/portal'
import { syncPaymentStatus } from '@/api/generated/endpoints/public-payment/public-payment'
import type { InvoiceSummaryDto } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { InvoiceLinesCard, InvoiceStatusBadge, PaymentsCard } from '@/components/billing/InvoiceDocument'
import { Button } from '@/components/ui/button'
import { Badge, Card, CardContent, CardHeader, CardTitle, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { CYCLE_UNIT, formatAmount, invoiceNumber, SUBSCRIPTION_STATUS_META, subscriptionNumber } from '@/lib/billing'
import { QUOTE_STATUS_META, quoteLabel } from '@/lib/cpq'
import { formatDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import { NotFoundPage } from '@/pages/NotFoundPage'

/** Starts a card payment and leaves for the checkout (Stripe test mode or the built-in test checkout). */
function usePay() {
  const [paying, setPaying] = useState<string | null>(null)
  const pay = async (invoiceId: string) => {
    setPaying(invoiceId)
    try {
      const { url } = await payPortalInvoice(invoiceId)
      window.location.assign(url)
    } catch (error) {
      toast.error(problemMessage(error))
      setPaying(null)
    }
  }
  return { paying, pay }
}

export function PortalHomePage() {
  const { user } = useAuth()
  const query = useGetPortalSummary()
  const { paying, pay } = usePay()

  if (query.isError) return <ErrorState message="Could not load your account." onRetry={() => void query.refetch()} />
  if (query.isPending)
    return (
      <div className="space-y-4" aria-label="Loading">
        <Skeleton className="h-8 w-64" />
        <Skeleton className="h-28 w-full" />
        <Skeleton className="h-60 w-full" />
      </div>
    )

  const s = query.data
  const nextDue = s.recentInvoices.filter((i) => i.amountDue > 0).sort((a, b) => a.dueDate.localeCompare(b.dueDate))[0]

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">Hi {user?.displayName.split(' ')[0]}</h1>
        <p className="text-muted-foreground">
          {s.companyName}’s account with {s.tenantName}
        </p>
      </div>

      <Card className={cn('overflow-hidden', s.overdueBalance > 0 && 'border-destructive/40')}>
        <CardContent className="flex flex-col gap-4 p-5 sm:flex-row sm:items-center sm:justify-between">
          <div>
            <p className="text-sm text-muted-foreground">Balance due</p>
            <p className="text-3xl font-semibold tabular-nums">{formatAmount(s.openBalance, s.currency)}</p>
            <p className="text-sm text-muted-foreground">
              {s.openInvoiceCount === 0 ? 'You’re all paid up — thank you.' : `${s.openInvoiceCount} unpaid invoice${s.openInvoiceCount === 1 ? '' : 's'}`}
              {s.overdueBalance > 0 && <span className="font-medium text-destructive"> · {formatAmount(s.overdueBalance, s.currency)} overdue</span>}
            </p>
          </div>
          {nextDue && (
            <div className="flex flex-col items-start gap-1 sm:items-end">
              <Button size="lg" loading={paying === nextDue.id} onClick={() => void pay(nextDue.id)}>
                <CreditCard aria-hidden /> Pay {invoiceNumber(nextDue.number)} · {formatAmount(nextDue.amountDue, nextDue.currency)}
              </Button>
              <span className="text-xs text-muted-foreground">Due {formatDate(nextDue.dueDate)}</span>
            </div>
          )}
        </CardContent>
      </Card>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,1.4fr)_minmax(0,1fr)]">
        <Card className="overflow-hidden">
          <CardHeader className="flex-row items-center justify-between">
            <CardTitle>Recent invoices</CardTitle>
            <Link to="/portal/invoices" className="text-sm font-medium text-primary hover:underline">
              View all
            </Link>
          </CardHeader>
          {s.recentInvoices.length === 0 ? (
            <CardContent>
              <EmptyState icon={<Receipt />} title="No invoices yet" />
            </CardContent>
          ) : (
            <InvoiceList invoices={s.recentInvoices} />
          )}
        </Card>

        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle className="flex items-center gap-2">
                <Repeat className="size-4 text-primary" aria-hidden /> Subscriptions
              </CardTitle>
            </CardHeader>
            <CardContent className="space-y-3 text-sm">
              {s.subscriptions.length === 0 && <p className="text-muted-foreground">No active subscriptions.</p>}
              {s.subscriptions.map((sub) => (
                <div key={sub.id} className="rounded-lg border p-3">
                  <div className="flex items-center justify-between gap-2">
                    <span className="font-mono text-xs text-muted-foreground">{subscriptionNumber(sub.number)}</span>
                    <Badge tone={SUBSCRIPTION_STATUS_META[sub.status].tone}>{SUBSCRIPTION_STATUS_META[sub.status].label}</Badge>
                  </div>
                  <p className="mt-1 font-medium">{sub.items.join(', ')}</p>
                  <p className="text-muted-foreground">
                    {formatAmount(sub.amountPerCycle, sub.currency)} per {CYCLE_UNIT[sub.billingCycle]} ·{' '}
                    {sub.cancelAtPeriodEnd ? `ends ${formatDate(sub.currentPeriodEnd)}` : `next invoice ${formatDate(sub.nextBillingDate)}`}
                  </p>
                </div>
              ))}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle className="flex items-center gap-2">
                <FileText className="size-4 text-primary" aria-hidden /> Quotes
              </CardTitle>
            </CardHeader>
            <CardContent className="space-y-2 text-sm">
              {s.quotes.length === 0 && <p className="text-muted-foreground">No quotes shared with you.</p>}
              {s.quotes.map((q) => (
                <div key={q.id} className="flex items-center justify-between gap-3">
                  <div className="min-w-0">
                    {q.publicUrl ? (
                      <a href={q.publicUrl} className="block truncate font-medium text-primary hover:underline">
                        {q.title}
                      </a>
                    ) : (
                      <p className="truncate font-medium">{q.title}</p>
                    )}
                    <p className="text-xs text-muted-foreground">
                      {quoteLabel(q.number, q.version)} · {formatAmount(q.total, q.currency)}
                    </p>
                  </div>
                  <Badge tone={QUOTE_STATUS_META[q.status].tone}>{QUOTE_STATUS_META[q.status].label}</Badge>
                </div>
              ))}
            </CardContent>
          </Card>
        </div>
      </div>
    </div>
  )
}

function InvoiceList({ invoices }: { invoices: InvoiceSummaryDto[] }) {
  return (
    <ul className="divide-y border-t text-sm">
      {invoices.map((inv) => (
        <li key={inv.id}>
          <Link to="/portal/invoices/$invoiceId" params={{ invoiceId: inv.id }} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 px-5 py-3 hover:bg-muted/40">
            <span className="flex items-center gap-3">
              <span className="font-mono font-medium">{invoiceNumber(inv.number)}</span>
              <InvoiceStatusBadge status={inv.status} daysOverdue={inv.daysOverdue} />
            </span>
            <span className="text-muted-foreground">Due {formatDate(inv.dueDate)}</span>
            <span className="tabular-nums">
              {inv.amountDue > 0 ? <strong>{formatAmount(inv.amountDue, inv.currency)} due</strong> : formatAmount(inv.total, inv.currency)}
            </span>
          </Link>
        </li>
      ))}
    </ul>
  )
}

export function PortalInvoicesPage() {
  const query = useListPortalInvoices()
  return (
    <div className="space-y-5">
      <h1 className="text-2xl font-semibold tracking-tight">Invoices</h1>
      {query.isError ? (
        <ErrorState message="Could not load your invoices." onRetry={() => void query.refetch()} />
      ) : query.isPending ? (
        <Skeleton className="h-80 w-full" />
      ) : query.data.length === 0 ? (
        <EmptyState icon={<Receipt />} title="No invoices yet" description="Invoices appear here as soon as they are issued." />
      ) : (
        <Card className="overflow-hidden">
          <InvoiceList invoices={query.data} />
        </Card>
      )}
    </div>
  )
}

export function PortalInvoicePage({ invoiceId, paidToken }: { invoiceId: string; paidToken?: string }) {
  const queryClient = useQueryClient()
  const query = useGetPortalInvoice(invoiceId)
  const { paying, pay } = usePay()
  const [downloading, setDownloading] = useState(false)
  const synced = useRef(false)

  // Back from Stripe Checkout: confirm the session right away (the webhook may arrive a moment later).
  useEffect(() => {
    if (!paidToken || synced.current) return
    synced.current = true
    syncPaymentStatus(paidToken)
      .then(async (r) => {
        await invalidateApi(queryClient, '/api/portal')
        if (r.status === 'Completed') toast.success('Payment received — thank you!')
      })
      .catch(() => undefined)
  }, [paidToken, queryClient])

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this invoice." onRetry={() => void query.refetch()} />
  if (query.isPending) return <Skeleton className="h-96 w-full" />

  const inv = query.data
  const s = inv.summary
  const number = invoiceNumber(s.number)

  return (
    <div className="space-y-5">
      <Link to="/portal/invoices" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Invoices
      </Link>
      <div className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div>
          <InvoiceStatusBadge status={s.status} daysOverdue={s.daysOverdue} />
          <h1 className="mt-1 font-mono text-2xl font-semibold">{number}</h1>
          <p className="text-sm text-muted-foreground">
            Issued {formatDate(s.issueDate)} · due {formatDate(s.dueDate)}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Button
            variant="outline"
            loading={downloading}
            onClick={async () => {
              setDownloading(true)
              try {
                await apiDownload(`/api/portal/invoices/${invoiceId}/pdf`, `${number}.pdf`)
              } catch (error) {
                toast.error(problemMessage(error))
              } finally {
                setDownloading(false)
              }
            }}
          >
            <Download aria-hidden /> Download PDF
          </Button>
          {inv.actions.canPay && (
            <Button size="lg" loading={paying === invoiceId} onClick={() => void pay(invoiceId)}>
              <CreditCard aria-hidden /> Pay {formatAmount(s.amountDue, s.currency)}
            </Button>
          )}
        </div>
      </div>
      <div className="grid gap-5 lg:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)]">
        <InvoiceLinesCard invoice={inv} />
        <PaymentsCard invoice={inv} showLinks={false} />
      </div>
    </div>
  )
}
