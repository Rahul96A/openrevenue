import { useEffect, useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, CreditCard, FlaskConical, Lock, XCircle } from 'lucide-react'
import { getGetPublicPaymentQueryKey, simulatePayment, useGetPublicPayment } from '@/api/generated/endpoints/public-payment/public-payment'
import type { PublicPaymentDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { LogoMark } from '@/components/brand/Logo'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/form'
import { Card, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { formatAmount, TEST_CARDS } from '@/lib/billing'
import { formatDateTime } from '@/lib/format'

/**
 * Hosted payment page behind a payment link (no login: the token is the credential).
 * With Stripe test keys configured it forwards to Stripe Checkout; otherwise it is OpenRevenue's own test checkout,
 * which accepts only Stripe's documented test card numbers and never charges anything.
 */
export function PayPage({ token }: { token: string }) {
  const query = useGetPublicPayment(token, { query: { retry: false, refetchOnWindowFocus: false } })

  if (query.isPending)
    return (
      <Shell>
        <Skeleton className="h-72 w-full" />
      </Shell>
    )
  if (query.isError) {
    const gone = query.error instanceof ApiError && (query.error.status === 410 || query.error.status === 404)
    return (
      <Shell>
        <Card className="p-8 text-center">
          <XCircle className="mx-auto size-10 text-muted-foreground" aria-hidden />
          <h1 className="mt-3 text-xl font-semibold">{gone ? 'This payment link is no longer valid' : 'We couldn’t load this payment'}</h1>
          <p className="mt-2 text-sm text-muted-foreground">{gone ? 'Ask for a new link, or pay from your customer portal.' : problemMessage(query.error)}</p>
        </Card>
      </Shell>
    )
  }
  return <Checkout token={token} payment={query.data} />
}

function Shell({ payment, children }: { payment?: PublicPaymentDto; children: React.ReactNode }) {
  return (
    <div className="min-h-dvh bg-muted/40">
      <div className="h-1.5" style={{ backgroundColor: payment?.accentColor ?? 'var(--primary)' }} aria-hidden />
      <main className="mx-auto max-w-md px-4 py-10">
        {payment && (
          <p className="mb-4 text-lg font-semibold" style={{ color: payment.accentColor }}>
            {payment.tenantName}
          </p>
        )}
        {children}
        <p className="mt-6 flex items-center justify-center gap-1.5 text-xs text-muted-foreground">
          <LogoMark className="size-4" /> Payments by OpenRevenue
        </p>
      </main>
    </div>
  )
}

function Checkout({ token, payment }: { token: string; payment: PublicPaymentDto }) {
  const queryClient = useQueryClient()
  const { hasRole } = useAuth()
  const [card, setCard] = useState('')
  const [name, setName] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [paying, setPaying] = useState(false)

  // Stripe-backed links: go straight to Stripe Checkout.
  useEffect(() => {
    if (payment.redirectUrl) window.location.assign(payment.redirectUrl)
  }, [payment.redirectUrl])

  const amount = formatAmount(payment.amount, payment.currency)

  if (payment.status === 'Completed' || payment.invoiceStatus === 'Paid') {
    return (
      <Shell payment={payment}>
        <Card className="p-8 text-center">
          <CheckCircle2 className="mx-auto size-12 text-success" aria-hidden />
          <h1 className="mt-3 text-xl font-semibold">Payment received</h1>
          <p className="mt-1 text-sm text-muted-foreground">
            {payment.invoiceNumber} is paid{payment.paidAt ? ` · ${formatDateTime(payment.paidAt)}` : ''}. A receipt is on its way by email.
          </p>
          {hasRole('Customer') && (
            <Button asChild className="mt-5">
              <Link to="/portal">Back to your portal</Link>
            </Button>
          )}
        </Card>
      </Shell>
    )
  }

  if (payment.status === 'Expired') {
    return (
      <Shell payment={payment}>
        <Card className="p-8 text-center">
          <XCircle className="mx-auto size-10 text-muted-foreground" aria-hidden />
          <h1 className="mt-3 text-xl font-semibold">This payment link has expired</h1>
          <p className="mt-2 text-sm text-muted-foreground">Pay {payment.invoiceNumber} from your customer portal, or ask for a new link.</p>
        </Card>
      </Shell>
    )
  }

  if (payment.redirectUrl) {
    return (
      <Shell payment={payment}>
        <Card className="p-8 text-center text-sm text-muted-foreground">Redirecting to Stripe Checkout…</Card>
      </Shell>
    )
  }

  const digits = card.replace(/\D/g, '')

  return (
    <Shell payment={payment}>
      <Card className="overflow-hidden">
        <div className="border-b bg-muted/40 px-6 py-5">
          <p className="text-sm text-muted-foreground">
            {payment.invoiceNumber} · {payment.companyName}
          </p>
          <p className="mt-1 text-3xl font-semibold tabular-nums">{amount}</p>
        </div>
        <form
          className="space-y-4 p-6"
          onSubmit={async (e) => {
            e.preventDefault()
            setPaying(true)
            setError(null)
            try {
              const result = await simulatePayment(token, { cardNumber: digits, nameOnCard: name.trim() || null })
              queryClient.setQueryData(getGetPublicPaymentQueryKey(token), result)
            } catch (err) {
              setError(problemMessage(err))
            } finally {
              setPaying(false)
            }
          }}
        >
          <div role="note" className="flex gap-3 rounded-lg border border-warning/40 bg-warning/10 p-3 text-sm">
            <FlaskConical className="mt-0.5 size-4 shrink-0" aria-hidden />
            <p>
              <strong>Test checkout.</strong> No real card is charged. Use <button type="button" className="font-mono font-medium underline" onClick={() => setCard(TEST_CARDS.success)}>{TEST_CARDS.success}</button> to succeed or{' '}
              <button type="button" className="font-mono underline" onClick={() => setCard(TEST_CARDS.declined)}>{TEST_CARDS.declined}</button> to see a decline.
            </p>
          </div>
          {error && <ErrorState title="Payment failed" message={error} />}
          <Field label="Card number" htmlFor="pay-card">
            <Input
              id="pay-card"
              inputMode="numeric"
              autoComplete="off"
              placeholder="4242 4242 4242 4242"
              value={card}
              onChange={(e) => setCard(e.target.value.replace(/[^\d ]/g, '').slice(0, 23))}
              autoFocus
            />
          </Field>
          <div className="grid grid-cols-2 gap-3">
            <Field label="Expiry" htmlFor="pay-exp" hint="Any future date">
              <Input id="pay-exp" autoComplete="off" placeholder="12 / 34" defaultValue="12 / 34" />
            </Field>
            <Field label="CVC" htmlFor="pay-cvc" hint="Any 3 digits">
              <Input id="pay-cvc" autoComplete="off" inputMode="numeric" placeholder="123" defaultValue="123" maxLength={4} />
            </Field>
          </div>
          <Field label="Name on card" htmlFor="pay-name">
            <Input id="pay-name" autoComplete="off" value={name} onChange={(e) => setName(e.target.value)} />
          </Field>
          <Button type="submit" size="lg" className="w-full" disabled={digits.length < 15} loading={paying}>
            <CreditCard aria-hidden /> Pay {amount}
          </Button>
          <p className="flex items-center justify-center gap-1.5 text-xs text-muted-foreground">
            <Lock className="size-3" aria-hidden /> Card details are only checked against Stripe’s test numbers and never stored.
          </p>
        </form>
      </Card>
    </Shell>
  )
}
