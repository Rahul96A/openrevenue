import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, Download, FileSignature, Info, Keyboard, PenLine, ShieldCheck, XCircle } from 'lucide-react'
import { acceptPublicQuote, declinePublicQuote, getGetPublicQuoteQueryKey, useGetPublicQuote } from '@/api/generated/endpoints/public-quote/public-quote'
import type { PublicQuoteDto, SignatureMethod } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { LogoMark } from '@/components/brand/Logo'
import { SignaturePad } from '@/components/public/SignaturePad'
import { FloatingChat } from '@/components/ai/FloatingChat'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Textarea } from '@/components/ui/form'
import { Card, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { problemMessage } from '@/lib/api-helpers'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'

/** Customer-facing quote page behind the emailed link. No login: the unguessable token is the credential. */
export function PublicQuotePage({ token }: { token: string }) {
  const query = useGetPublicQuote(token, { query: { retry: false, refetchOnWindowFocus: false } })

  if (query.isPending) {
    return (
      <Shell>
        <div className="space-y-4" aria-label="Loading quote">
          <Skeleton className="h-10 w-2/3" />
          <Skeleton className="h-64 w-full" />
        </div>
      </Shell>
    )
  }

  if (query.isError) {
    const gone = query.error instanceof ApiError && (query.error.status === 410 || query.error.status === 404)
    return (
      <Shell>
        <Card className="mx-auto max-w-lg p-8 text-center">
          <XCircle className="mx-auto size-10 text-muted-foreground" aria-hidden />
          <h1 className="mt-3 text-xl font-semibold">{gone ? 'This quote link is no longer available' : 'We couldn’t load this quote'}</h1>
          <p className="mt-2 text-sm text-muted-foreground">{problemMessage(query.error, 'Please try again in a moment.')}</p>
          {!gone && (
            <Button className="mt-4" onClick={() => void query.refetch()}>
              Try again
            </Button>
          )}
        </Card>
      </Shell>
    )
  }

  return <QuoteView token={token} quote={query.data} />
}

function Shell({ accent, tenantName, children }: { accent?: string; tenantName?: string; children: React.ReactNode }) {
  return (
    <div className="min-h-dvh bg-muted/40">
      <div className="h-1.5" style={{ backgroundColor: accent ?? 'var(--primary)' }} aria-hidden />
      <header className="mx-auto flex max-w-5xl items-center justify-between px-4 py-5 sm:px-6">
        <span className="text-lg font-semibold" style={accent ? { color: accent } : undefined}>
          {tenantName ?? ''}
        </span>
        <span className="flex items-center gap-1.5 text-xs text-muted-foreground">
          <LogoMark className="size-5" /> Secured by OpenRevenue
        </span>
      </header>
      <main className="mx-auto max-w-5xl px-4 pb-28 sm:px-6">{children}</main>
    </div>
  )
}

function QuoteView({ token, quote }: { token: string; quote: PublicQuoteDto }) {
  const [downloading, setDownloading] = useState(false)
  const t = quote.totals
  const accepted = quote.status === 'Accepted'
  const declined = quote.status === 'Declined'

  const download = async () => {
    setDownloading(true)
    try {
      await apiDownload(`/api/public/quotes/${encodeURIComponent(token)}/pdf`, `${quote.quoteNumber}.pdf`)
    } finally {
      setDownloading(false)
    }
  }

  return (
    <Shell accent={quote.accentColor} tenantName={quote.tenantName}>
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_22rem]">
        <div className="space-y-6">
          <Card className="p-6">
            <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
              <div>
                <p className="font-mono text-xs text-muted-foreground">
                  {quote.quoteNumber} · version {quote.version}
                </p>
                <h1 className="mt-1 text-2xl font-semibold tracking-tight">{quote.title}</h1>
                <p className="mt-1 text-sm text-muted-foreground">
                  Prepared for <strong className="text-foreground">{quote.companyName}</strong>
                  {quote.contactName && ` · ${quote.contactName}`}
                  {quote.preparedBy && ` · by ${quote.preparedBy}`}
                </p>
              </div>
              <Button variant="outline" onClick={() => void download()} loading={downloading}>
                <Download aria-hidden /> {accepted ? 'Signed PDF' : 'PDF'}
              </Button>
            </div>
            {quote.headerText && <p className="mt-4 text-sm text-muted-foreground">{quote.headerText}</p>}
          </Card>

          <Card className="overflow-hidden">
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <caption className="sr-only">Quote line items</caption>
                <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                  <tr>
                    <th scope="col" className="px-5 py-2.5 font-medium">Item</th>
                    <th scope="col" className="px-3 py-2.5 text-right font-medium">Qty</th>
                    <th scope="col" className="hidden px-3 py-2.5 text-right font-medium sm:table-cell">Unit price</th>
                    <th scope="col" className="px-5 py-2.5 text-right font-medium">Amount</th>
                  </tr>
                </thead>
                <tbody className="divide-y">
                  {quote.lines.map((l, i) => (
                    <tr key={`${l.sku}-${i}`} className="align-top">
                      <td className="px-5 py-3">
                        <p className="font-medium">{l.name}</p>
                        {l.description && <p className="text-xs text-muted-foreground">{l.description}</p>}
                      </td>
                      <td className="whitespace-nowrap px-3 py-3 text-right tabular-nums">
                        {l.quantity} <span className="text-xs text-muted-foreground">{l.unit}</span>
                      </td>
                      <td className="hidden whitespace-nowrap px-3 py-3 text-right tabular-nums text-muted-foreground sm:table-cell">
                        {formatMoney(l.listUnitPrice, quote.currency, { maximumFractionDigits: 2 })}
                        {l.discountPercent > 0 && <span className="block text-xs text-success">−{l.discountPercent}%</span>}
                      </td>
                      <td className="whitespace-nowrap px-5 py-3 text-right">
                        <span className="font-medium tabular-nums">{formatMoney(l.netAmount, quote.currency, { maximumFractionDigits: 2 })}</span>
                        <span className="block text-xs text-muted-foreground">{l.cadence}</span>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <dl className="ml-auto max-w-sm space-y-1.5 border-t p-5 text-sm">
              <div className="flex justify-between">
                <dt className="text-muted-foreground">List price (first year)</dt>
                <dd className="tabular-nums">{formatMoney(t.listTotal, quote.currency)}</dd>
              </div>
              {t.discountTotal > 0 && (
                <div className="flex justify-between text-success">
                  <dt>Your discount</dt>
                  <dd className="tabular-nums">−{formatMoney(t.discountTotal, quote.currency)}</dd>
                </div>
              )}
              <div className="flex items-baseline justify-between border-t pt-2">
                <dt className="font-medium">Total (first year)</dt>
                <dd className="text-xl font-semibold tabular-nums" style={{ color: quote.accentColor }}>
                  {formatMoney(t.total, quote.currency)}
                </dd>
              </div>
              <p className="text-xs text-muted-foreground">Recurring {formatMoney(t.recurringAnnualTotal, quote.currency)}/yr · one-time {formatMoney(t.oneTimeTotal, quote.currency)} · taxes added at invoicing</p>
            </dl>
          </Card>

          {(quote.terms || quote.notes) && (
            <Card className="space-y-4 p-6 text-sm">
              {quote.notes && (
                <section>
                  <h2 className="font-medium">Notes</h2>
                  <p className="mt-1 whitespace-pre-line text-muted-foreground">{quote.notes}</p>
                </section>
              )}
              {quote.terms && (
                <section>
                  <h2 className="font-medium">Terms</h2>
                  <p className="mt-1 whitespace-pre-line text-xs text-muted-foreground">{quote.terms}</p>
                </section>
              )}
            </Card>
          )}
          {quote.footerText && <p className="text-center text-xs text-muted-foreground">{quote.footerText}</p>}
        </div>

        <aside className="lg:sticky lg:top-6 lg:self-start">
          {accepted && quote.signature ? (
            <Card className="space-y-3 p-6">
              <CheckCircle2 className="size-8 text-success" aria-hidden />
              <h2 className="text-lg font-semibold">Accepted — thank you!</h2>
              <p className="text-sm text-muted-foreground">
                Signed by <strong className="text-foreground">{quote.signature.signerName}</strong> on {formatDateTime(quote.signature.signedAt)}.
                {quote.signature.contractNumber && <> Contract {quote.signature.contractNumber} is now active.</>}
              </p>
              <p className="break-all rounded-md bg-muted p-2 font-mono text-[11px] text-muted-foreground" title="SHA-256 of the document you accepted">
                SHA-256 {quote.signature.documentSha256}
              </p>
              <Button className="w-full" onClick={() => void download()} loading={downloading}>
                <Download aria-hidden /> Download signed copy
              </Button>
            </Card>
          ) : declined ? (
            <Card className="space-y-2 p-6">
              <XCircle className="size-8 text-muted-foreground" aria-hidden />
              <h2 className="text-lg font-semibold">Quote declined</h2>
              <p className="text-sm text-muted-foreground">
                You declined this quote{quote.declinedAt ? ` on ${formatDate(quote.declinedAt)}` : ''}. {quote.preparedBy ?? 'Your contact'} has been notified and may follow up with an updated offer.
              </p>
            </Card>
          ) : (
            <AcceptPanel token={token} quote={quote} />
          )}
        </aside>
      </div>
      <FloatingChat
        label="Questions? Ask us"
        title="Quote assistant"
        description={`Answers from this quote and ${quote.tenantName}'s published FAQ. Anything else goes to your account manager.`}
        endpoint={`/api/public/quotes/${encodeURIComponent(token)}/chat`}
        authenticated={false}
        accentColor={quote.accentColor}
        suggestions={['Is our data encrypted at rest?', 'What does the quote include?', 'Can we cancel at any time?', 'Can you do a better price?']}
      />
    </Shell>
  )
}

function AcceptPanel({ token, quote }: { token: string; quote: PublicQuoteDto }) {
  const queryClient = useQueryClient()
  const [method, setMethod] = useState<SignatureMethod>('Typed')
  const [name, setName] = useState(quote.contactName ?? '')
  const [email, setEmail] = useState(quote.contactEmail ?? '')
  const [typed, setTyped] = useState(quote.contactName ?? '')
  const [drawn, setDrawn] = useState<string | null>(null)
  const [agree, setAgree] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [signing, setSigning] = useState(false)
  const [declining, setDeclining] = useState(false)

  const ready = name.trim() !== '' && /\S+@\S+\.\S+/.test(email) && agree && (method === 'Typed' ? typed.trim() !== '' : drawn !== null)

  const sign = async (e: React.FormEvent) => {
    e.preventDefault()
    if (!ready) return
    setSigning(true)
    setError(null)
    try {
      const result = await acceptPublicQuote(token, {
        signerName: name.trim(),
        signerEmail: email.trim(),
        method,
        typedName: method === 'Typed' ? typed.trim() : null,
        drawnImageDataUrl: method === 'Drawn' ? drawn : null,
        acceptTerms: agree,
      })
      queryClient.setQueryData(getGetPublicQuoteQueryKey(token), result)
    } catch (err) {
      setError(problemMessage(err))
    } finally {
      setSigning(false)
    }
  }

  return (
    <Card className="p-6">
      <form onSubmit={sign} className="space-y-4" noValidate>
        <div>
          <h2 className="flex items-center gap-2 text-lg font-semibold">
            <FileSignature className="size-5" style={{ color: quote.accentColor }} aria-hidden /> Accept & sign
          </h2>
          <p className="mt-1 text-xs text-muted-foreground">Valid until {formatDate(quote.validUntil)}</p>
        </div>

        {error && <ErrorState title="Couldn’t sign" message={error} />}

        <Field label="Full name" htmlFor="signer-name">
          <Input id="signer-name" autoComplete="name" value={name} onChange={(e) => setName(e.target.value)} maxLength={200} />
        </Field>
        <Field label="Work email" htmlFor="signer-email">
          <Input id="signer-email" type="email" autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} maxLength={256} />
        </Field>

        <div role="radiogroup" aria-label="Signature method" className="grid grid-cols-2 gap-1 rounded-lg bg-muted p-1">
          {(
            [
              ['Typed', 'Type', Keyboard],
              ['Drawn', 'Draw', PenLine],
            ] as const
          ).map(([value, label, Icon]) => (
            <button
              key={value}
              type="button"
              role="radio"
              aria-checked={method === value}
              onClick={() => setMethod(value)}
              className={cn('flex items-center justify-center gap-1.5 rounded-md py-1.5 text-sm font-medium', method === value ? 'bg-card shadow-sm' : 'text-muted-foreground')}
            >
              <Icon className="size-4" aria-hidden /> {label}
            </button>
          ))}
        </div>

        {method === 'Typed' ? (
          <Field label="Type your signature" htmlFor="typed-signature">
            <Input id="typed-signature" value={typed} onChange={(e) => setTyped(e.target.value)} maxLength={200} />
            {typed.trim() && (
              <p className="mt-2 rounded-lg border bg-white px-3 py-4 text-center text-3xl text-blue-900" style={{ fontFamily: '"Segoe Script", "Brush Script MT", "Lucida Handwriting", cursive' }} aria-hidden>
                {typed}
              </p>
            )}
          </Field>
        ) : (
          <SignaturePad onChange={setDrawn} />
        )}

        <label className="flex items-start gap-2 text-xs leading-relaxed">
          <input type="checkbox" checked={agree} onChange={(e) => setAgree(e.target.checked)} className="mt-0.5 size-4 shrink-0 accent-[var(--primary)]" />
          <span>{quote.consentText}</span>
        </label>

        <Button type="submit" className="w-full" disabled={!ready} loading={signing} style={ready ? { backgroundColor: quote.accentColor } : undefined}>
          <ShieldCheck aria-hidden /> Accept and sign
        </Button>

        <p className="flex gap-1.5 rounded-md bg-warning/10 p-2 text-[11px] leading-snug text-muted-foreground">
          <Info className="mt-px size-3.5 shrink-0" aria-hidden />
          Demo e-signature — not a legally certified e-signature provider.
        </p>

        <button type="button" onClick={() => setDeclining(true)} className="w-full text-center text-xs text-muted-foreground underline-offset-2 hover:underline">
          Decline this quote
        </button>
      </form>
      <DeclineDialog token={token} open={declining} onOpenChange={setDeclining} />
    </Card>
  )
}

function DeclineDialog({ token, open, onOpenChange }: { token: string; open: boolean; onOpenChange: (open: boolean) => void }) {
  const queryClient = useQueryClient()
  const [reason, setReason] = useState('')
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setPending(true)
    try {
      const result = await declinePublicQuote(token, { reason: reason.trim() })
      queryClient.setQueryData(getGetPublicQuoteQueryKey(token), result)
      onOpenChange(false)
    } catch (err) {
      setError(problemMessage(err))
    } finally {
      setPending(false)
    }
  }

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title="Decline this quote?" description="Your contact will see your reason and can follow up with a revised offer.">
        <form onSubmit={submit} className="space-y-4">
          {error && <ErrorState message={error} />}
          <Field label="What didn’t work for you?" htmlFor="decline-reason">
            <Textarea id="decline-reason" rows={3} maxLength={1000} value={reason} onChange={(e) => setReason(e.target.value)} autoFocus />
          </Field>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              Keep reviewing
            </Button>
            <Button type="submit" variant="destructive" disabled={reason.trim() === ''} loading={pending}>
              Decline quote
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
