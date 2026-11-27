import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Copy, Download, GitCompare, Link2, Plus, Save, Send, Trash2, Undo2, X } from 'lucide-react'
import { toast } from 'sonner'
import { useListContacts } from '@/api/generated/endpoints/contacts/contacts'
import { useGetPriceBook, useListPriceBooks, useListQuoteTemplates } from '@/api/generated/endpoints/catalog/catalog'
import {
  approveQuote,
  deleteQuote,
  getGetQuoteQueryKey,
  previewQuote,
  rejectQuote,
  reviseQuote,
  sendQuote,
  submitQuote,
  updateQuote,
  useGetQuote,
} from '@/api/generated/endpoints/quotes/quotes'
import type { PriceBookEntryDto, QuoteApprovalDto, QuoteDetailDto, QuoteLineDto, UpdateQuoteRequest } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { ApprovalSteps, GuardrailPanel, QuoteDiffDialog } from '@/components/cpq/QuotePanels'
import { QuoteStatusBadge } from '@/components/cpq/QuoteStatusBadge'
import { Button } from '@/components/ui/button'
import { ConfirmDialog, Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select, Textarea } from '@/components/ui/form'
import { Card, CardContent, CardHeader, CardTitle, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { cadence, contractNumber, quoteLabel, quoteNumber } from '@/lib/cpq'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { useDebounced } from '@/lib/hooks'
import { cn } from '@/lib/utils'
import { NotFoundPage } from '@/pages/NotFoundPage'

export function QuoteBuilderPage({ quoteId }: { quoteId: string }) {
  const query = useGetQuote(quoteId)

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this quote." onRetry={() => void query.refetch()} />
  if (query.isPending) {
    return (
      <div className="mx-auto max-w-7xl space-y-4" aria-label="Loading quote">
        <Skeleton className="h-8 w-80" />
        <Skeleton className="h-24 w-full" />
        <Skeleton className="h-96 w-full" />
      </div>
    )
  }

  // Remount the workspace whenever the saved quote changes so the draft state starts from the server copy.
  return <QuoteWorkspace key={`${query.data.summary.id}:${query.data.updatedAt ?? ''}:${query.data.summary.status}`} quote={query.data} />
}

interface DraftLine {
  key: string
  productId: string
  quantity: string
  discount: string
}

interface DraftState {
  title: string
  contactId: string
  validUntil: string
  priceBookId: string
  templateId: string
  terms: string
  notes: string
  lines: DraftLine[]
}

let lineSeq = 0
const newKey = () => `l${++lineSeq}`

function toDraft(q: QuoteDetailDto): DraftState {
  return {
    title: q.summary.title,
    contactId: q.contactId ?? '',
    validUntil: q.summary.validUntil,
    priceBookId: q.priceBookId,
    templateId: q.templateId ?? '',
    terms: q.terms ?? '',
    notes: q.notes ?? '',
    lines: q.lines.map((l) => ({ key: newKey(), productId: l.productId, quantity: String(l.quantity), discount: String(l.discountPercent) })),
  }
}

/** Converts the draft to an API request; null while any number is incomplete/invalid. */
function toRequest(d: DraftState): UpdateQuoteRequest | null {
  const lines = d.lines.map((l) => ({ productId: l.productId, quantity: Number(l.quantity), discountPercent: Number(l.discount || 0), description: null }))
  const valid = d.title.trim() !== '' && d.validUntil !== '' && lines.every((l) => Number.isInteger(l.quantity) && l.quantity >= 1 && l.discountPercent >= 0 && l.discountPercent <= 100)
  if (!valid) return null
  return {
    title: d.title.trim(),
    contactId: d.contactId || null,
    validUntil: d.validUntil,
    priceBookId: d.priceBookId,
    templateId: d.templateId || null,
    terms: d.terms.trim() || null,
    notes: d.notes.trim() || null,
    lines,
  }
}

function QuoteWorkspace({ quote }: { quote: QuoteDetailDto }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const s = quote.summary
  const editable = quote.actions.canEdit

  const initial = useMemo(() => toDraft(quote), [quote])
  const [draft, setDraft] = useState<DraftState>(initial)
  const [busy, setBusy] = useState<string | null>(null)
  const [confirm, setConfirm] = useState<'send' | 'revise' | 'delete' | null>(null)
  const [comparing, setComparing] = useState(false)

  const request = useMemo(() => toRequest(draft), [draft])
  const dirty = editable && JSON.stringify(draft, (k, v) => (k === 'key' ? undefined : v)) !== JSON.stringify(initial, (k, v) => (k === 'key' ? undefined : v))
  const debouncedRequest = useDebounced(request, 350)

  // Live, server-side pricing + guardrails for unsaved changes.
  const preview = useQuery({
    queryKey: ['quote-preview', s.id, debouncedRequest],
    queryFn: ({ signal }) => previewQuote(s.id, debouncedRequest!, { signal }),
    enabled: dirty && debouncedRequest !== null,
    placeholderData: keepPreviousData,
    retry: false,
  })
  const live = dirty && preview.data !== undefined
  const shownLines: (QuoteLineDto | undefined)[] = live ? draft.lines.map((_, i) => preview.data!.lines[i]) : quote.lines
  const totals = live ? preview.data!.totals : quote.totals
  const guardrails = live ? preview.data!.guardrails : quote.guardrails

  useEffect(() => {
    if (!dirty) return
    const warn = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])

  const priceBook = useGetPriceBook(draft.priceBookId, { query: { enabled: editable, staleTime: 60_000 } })
  const entries = priceBook.data?.entries.filter((e) => e.productIsActive) ?? []
  const entryByProduct = new Map(entries.map((e) => [e.productId, e]))

  const applyResult = async (result: QuoteDetailDto, message?: string) => {
    queryClient.setQueryData(getGetQuoteQueryKey(result.summary.id), result)
    await invalidateApi(queryClient, '/api/quotes', '/api/approvals', '/api/activities', '/api/deals', '/api/crm')
    if (message) toast.success(message)
  }

  const run = async (label: string, action: () => Promise<void>) => {
    setBusy(label)
    try {
      await action()
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setBusy(null)
    }
  }

  const saveIfDirty = async () => {
    if (!dirty) return quote
    if (!request) throw new Error('Fix the highlighted fields first.')
    return updateQuote(s.id, request)
  }

  const save = () => run('save', async () => applyResult(await saveIfDirty(), 'Draft saved'))

  const submit = () =>
    run('submit', async () => {
      await saveIfDirty()
      const result = await submitQuote(s.id)
      await applyResult(result, result.summary.status === 'Approved' ? 'Approved automatically — within guardrails' : 'Submitted for approval')
    })

  const send = () =>
    run('send', async () => {
      await saveIfDirty()
      const result = await sendQuote(s.id)
      setConfirm(null)
      await applyResult(result, `Quote emailed to ${result.contactEmail}`)
    })

  const revise = () =>
    run('revise', async () => {
      const result = await reviseQuote(s.id)
      setConfirm(null)
      await applyResult(result, `Version ${result.summary.version} created`)
      await navigate({ to: '/quotes/$quoteId', params: { quoteId: result.summary.id } })
    })

  const remove = () =>
    run('delete', async () => {
      await deleteQuote(s.id)
      await invalidateApi(queryClient, '/api/quotes', '/api/activities')
      toast.success('Draft deleted')
      await navigate({ to: '/deals/$dealId', params: { dealId: s.dealId } })
    })

  const decide = async (approval: QuoteApprovalDto, approve: boolean, comment: string | null) => {
    try {
      const result = approve ? await approveQuote(s.id, approval.id, { comment }) : await rejectQuote(s.id, approval.id, { comment })
      await applyResult(result, approve ? 'Approved' : 'Rejected — the rep has been notified')
    } catch (error) {
      toast.error(problemMessage(error))
      throw error
    }
  }

  const update = (patch: Partial<DraftState>) => setDraft((d) => ({ ...d, ...patch }))
  const updateLine = (key: string, patch: Partial<DraftLine>) =>
    setDraft((d) => ({ ...d, lines: d.lines.map((l) => (l.key === key ? { ...l, ...patch } : l)) }))
  const addProduct = (productId: string) =>
    productId && setDraft((d) => ({ ...d, lines: [...d.lines, { key: newKey(), productId, quantity: '1', discount: '0' }] }))
  const removeLine = (key: string) => setDraft((d) => ({ ...d, lines: d.lines.filter((l) => l.key !== key) }))

  const needsApproval = guardrails.requiredApprovals.length > 0
  const latestVersion = quote.versions.at(-1)

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/deals/$dealId" params={{ dealId: s.dealId }} className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> {s.dealName}
      </Link>

      {/* Header */}
      <div className="flex flex-col gap-4 lg:flex-row lg:items-start lg:justify-between">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
            <span className="font-mono">{quoteLabel(s.number, s.version)}</span>
            <QuoteStatusBadge status={s.status} />
            {dirty && <span className="text-xs font-medium text-accent-foreground dark:text-warning">Unsaved changes</span>}
          </div>
          <h1 className="mt-1 text-2xl font-semibold tracking-tight">{s.title}</h1>
          <p className="mt-1 text-sm text-muted-foreground">
            <Link to="/companies/$companyId" params={{ companyId: s.companyId }} className="text-primary hover:underline">
              {s.companyName}
            </Link>
            {' · '}Owner {s.ownerName ?? 'Unassigned'} · Valid until {formatDate(s.validUntil)}
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          {quote.versions.length > 1 && (
            <Select
              aria-label="Version"
              className="w-auto"
              value={s.id}
              onChange={(e) => void navigate({ to: '/quotes/$quoteId', params: { quoteId: e.target.value } })}
            >
              {quote.versions.map((v) => (
                <option key={v.id} value={v.id}>
                  v{v.version} — {v.status}
                </option>
              ))}
            </Select>
          )}
          {s.version > 1 && (
            <Button variant="outline" onClick={() => setComparing(true)}>
              <GitCompare aria-hidden /> Compare
            </Button>
          )}
          <Button
            variant="outline"
            onClick={() => void run('pdf', () => apiDownload(`/api/quotes/${s.id}/pdf`, `${quoteNumber(s.number)}-v${s.version}.pdf`))}
            loading={busy === 'pdf'}
            title={dirty ? 'The PDF reflects the last saved version' : undefined}
          >
            <Download aria-hidden /> PDF
          </Button>
          {quote.actions.canDelete && (
            <Button variant="outline" onClick={() => setConfirm('delete')} aria-label="Delete draft">
              <Trash2 aria-hidden />
            </Button>
          )}
          {quote.actions.canRevise && (
            <Button variant="outline" onClick={() => setConfirm('revise')}>
              <Undo2 aria-hidden /> Revise
            </Button>
          )}
          {editable && (
            <Button variant="outline" onClick={save} disabled={!dirty || !request} loading={busy === 'save'}>
              <Save aria-hidden /> Save
            </Button>
          )}
          {editable && needsApproval && (
            <Button onClick={submit} disabled={!request || draft.lines.length === 0 || guardrails.violations.length > 0} loading={busy === 'submit'}>
              Submit for approval
            </Button>
          )}
          {(quote.actions.canSend || (editable && !needsApproval)) && (
            <Button
              onClick={() => setConfirm('send')}
              disabled={!quote.actions.canSend && !(editable && dirty && request && guardrails.violations.length === 0)}
              title={quote.actions.sendBlockedReason ?? undefined}
            >
              <Send aria-hidden /> {s.status === 'Sent' ? 'Resend' : 'Send to customer'}
            </Button>
          )}
        </div>
      </div>

      {quote.actions.sendBlockedReason && !dirty && ['Draft', 'Rejected', 'Approved'].includes(s.status) && (
        <p className="text-sm text-muted-foreground">
          <span className="font-medium text-foreground">Before sending:</span> {quote.actions.sendBlockedReason}
        </p>
      )}

      {quote.acceptance && (
        <div className="flex flex-wrap items-center gap-2 rounded-lg border border-success/30 bg-success/10 px-3 py-2 text-sm">
          <span className="font-medium">Signed by {quote.acceptance.signerName}</span>
          <span className="text-muted-foreground">
            {quote.acceptance.signerEmail} · {formatDateTime(quote.acceptance.signedAt)}
          </span>
          {quote.acceptance.contractId && quote.acceptance.contractNumber && (
            <Link to="/contracts/$contractId" params={{ contractId: quote.acceptance.contractId }} className="ml-auto font-medium text-primary hover:underline">
              Contract {contractNumber(quote.acceptance.contractNumber)} →
            </Link>
          )}
        </div>
      )}
      {quote.declineReason && s.status === 'Declined' && (
        <div className="rounded-lg border border-destructive/30 bg-destructive/5 px-3 py-2 text-sm">
          <span className="font-medium">Declined by the customer:</span> {quote.declineReason}
        </div>
      )}
      {quote.viewedAt && s.status === 'Sent' && <p className="text-sm text-muted-foreground">The customer opened this quote {formatDateTime(quote.viewedAt)}.</p>}

      {quote.publicUrl && (
        <div className="flex flex-wrap items-center gap-2 rounded-lg border bg-card px-3 py-2 text-sm">
          <Link2 className="size-4 text-primary" aria-hidden />
          <span className="text-muted-foreground">Customer link</span>
          <code className="min-w-0 flex-1 truncate rounded bg-muted px-2 py-0.5 text-xs">{quote.publicUrl}</code>
          <span className="text-xs text-muted-foreground">works until {formatDate(s.validUntil)}</span>
          <Button
            size="sm"
            variant="ghost"
            onClick={() => void navigator.clipboard.writeText(quote.publicUrl!).then(() => toast.success('Link copied'))}
            aria-label="Copy customer link"
          >
            <Copy aria-hidden />
          </Button>
        </div>
      )}

      <div className="space-y-3">
        {/* Live guardrails matter while editing; once submitted, the approval steps tell the story. */}
        {editable && (
          <GuardrailPanel guardrails={guardrails} hasLines={draft.lines.length > 0} live={live} />
        )}
        <ApprovalSteps approvals={quote.approvals} onDecide={decide} />
      </div>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,2fr)_minmax(18rem,1fr)]">
        {/* Line items */}
        <Card className="overflow-hidden">
          <CardHeader className="flex-row items-center justify-between">
            <CardTitle>Line items</CardTitle>
            {preview.isFetching && <span className="text-xs text-muted-foreground">Pricing…</span>}
            {preview.isError && dirty && <span className="text-xs text-destructive">{problemMessage(preview.error)}</span>}
          </CardHeader>
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-y bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2 font-medium">Product</th>
                  <th scope="col" className="w-24 px-2 py-2 text-right font-medium">Qty</th>
                  <th scope="col" className="px-2 py-2 text-right font-medium">Unit price</th>
                  <th scope="col" className="w-24 px-2 py-2 text-right font-medium">Disc. %</th>
                  <th scope="col" className="px-4 py-2 text-right font-medium">Amount</th>
                  {editable && <th scope="col" className="w-10" aria-label="Remove" />}
                </tr>
              </thead>
              <tbody className="divide-y">
                {(editable ? draft.lines : quote.lines).map((row, i) => {
                  const line = shownLines[i]
                  const draftLine = editable ? (row as DraftLine) : null
                  const entry: PriceBookEntryDto | undefined = draftLine ? entryByProduct.get(draftLine.productId) : undefined
                  const name = line?.name ?? entry?.productName ?? 'Product'
                  const type = line?.productType ?? entry?.productType ?? 'Recurring'
                  const period = line?.billingPeriod ?? entry?.billingPeriod
                  return (
                    <tr key={draftLine?.key ?? (row as QuoteLineDto).id} className="align-top">
                      <td className="px-4 py-3">
                        <p className="font-medium">{name}</p>
                        <p className="text-xs text-muted-foreground">
                          {line?.sku ?? entry?.sku} · {cadence(type, period)}
                          {line && line.pricingModel !== 'Flat' && ` · ${line.pricingModel.toLowerCase()} pricing`}
                        </p>
                      </td>
                      <td className="px-2 py-2 text-right">
                        {draftLine ? (
                          <Input
                            aria-label={`Quantity for ${name}`}
                            inputMode="numeric"
                            className="h-8 text-right"
                            value={draftLine.quantity}
                            aria-invalid={!/^\d+$/.test(draftLine.quantity) || Number(draftLine.quantity) < 1}
                            onChange={(e) => updateLine(draftLine.key, { quantity: e.target.value.replace(/[^\d]/g, '') })}
                          />
                        ) : (
                          <span className="tabular-nums">{line?.quantity}</span>
                        )}
                        <span className="mt-0.5 block text-[11px] text-muted-foreground">{line?.unit ?? entry?.unit}</span>
                      </td>
                      <td className="px-2 py-3 text-right tabular-nums text-muted-foreground">{line ? formatMoney(line.listUnitPrice, s.currency, { maximumFractionDigits: 2 }) : '…'}</td>
                      <td className="px-2 py-2 text-right">
                        {draftLine ? (
                          <Input
                            aria-label={`Discount percent for ${name}`}
                            inputMode="decimal"
                            className="h-8 text-right"
                            value={draftLine.discount}
                            aria-invalid={Number(draftLine.discount) > 100}
                            onChange={(e) => updateLine(draftLine.key, { discount: e.target.value.replace(/[^\d.]/g, '') })}
                          />
                        ) : (
                          <span className="tabular-nums">{line && line.discountPercent > 0 ? `${line.discountPercent}%` : '—'}</span>
                        )}
                      </td>
                      <td className="px-4 py-3 text-right">
                        <span className="font-medium tabular-nums">{line ? formatMoney(line.netAmount, s.currency, { maximumFractionDigits: 2 }) : '…'}</span>
                        <span className="block text-[11px] text-muted-foreground">{cadence(type, period)}</span>
                      </td>
                      {draftLine && (
                        <td className="py-2 pr-2">
                          <Button variant="ghost" size="icon" className="size-8" onClick={() => removeLine(draftLine.key)} aria-label={`Remove ${name}`}>
                            <X aria-hidden />
                          </Button>
                        </td>
                      )}
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
          {(editable ? draft.lines : quote.lines).length === 0 && (
            <div className="p-5">
              <EmptyState title="No line items yet" description={editable ? 'Add products from the price book below.' : undefined} />
            </div>
          )}
          {editable && (
            <div className="flex items-center gap-2 border-t bg-muted/30 p-3">
              <Plus className="size-4 text-muted-foreground" aria-hidden />
              <Select aria-label="Add product" value="" onChange={(e) => addProduct(e.target.value)} disabled={priceBook.isPending} className="max-w-md">
                <option value="">{priceBook.isPending ? 'Loading products…' : 'Add a product…'}</option>
                {(['Recurring', 'OneTime'] as const).map((type) => (
                  <optgroup key={type} label={type === 'Recurring' ? 'Subscriptions & add-ons' : 'One-time services'}>
                    {entries
                      .filter((e) => e.productType === type)
                      .map((e) => (
                        <option key={e.productId} value={e.productId}>
                          {e.productName} — {formatMoney(e.unitPrice, priceBook.data?.priceBook.currency)} {cadence(e.productType, e.billingPeriod)}
                          {e.pricingModel !== 'Flat' ? ' (tiered)' : ''}
                        </option>
                      ))}
                  </optgroup>
                ))}
              </Select>
            </div>
          )}
        </Card>

        {/* Side panel */}
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Totals</CardTitle>
            </CardHeader>
            <CardContent>
              <dl className="space-y-1.5 text-sm">
                <TotalRow label="List price (first year)" value={formatMoney(totals.listTotal, s.currency)} />
                {totals.discountTotal > 0 && <TotalRow label="Discount" value={`− ${formatMoney(totals.discountTotal, s.currency)}`} />}
                <TotalRow label="Recurring (annualized)" value={formatMoney(totals.recurringAnnualTotal, s.currency)} />
                <TotalRow label="One-time" value={formatMoney(totals.oneTimeTotal, s.currency)} />
                <div className="mt-2 flex items-baseline justify-between border-t pt-2">
                  <dt className="font-medium">Total (first year)</dt>
                  <dd className="text-xl font-semibold tabular-nums text-primary">{formatMoney(totals.total, s.currency)}</dd>
                </div>
                {totals.maxDiscountPercent > 0 && <p className="text-xs text-muted-foreground">Highest line discount: {totals.maxDiscountPercent}%</p>}
              </dl>
            </CardContent>
          </Card>

          <QuoteDetailsCard quote={quote} draft={draft} editable={editable} onChange={update} />
        </div>
      </div>

      <SendDialog
        open={confirm === 'send'}
        quote={quote}
        draftContactId={draft.contactId}
        pending={busy === 'send'}
        onCancel={() => setConfirm(null)}
        onConfirm={send}
      />
      <ConfirmDialog
        open={confirm === 'revise'}
        onOpenChange={(o) => !o && setConfirm(null)}
        title={`Create version ${(latestVersion?.version ?? s.version) + 1}?`}
        description={
          s.status === 'Sent'
            ? 'The current version is superseded and its customer link stops working. You can edit and resend the new version.'
            : 'The current version is superseded and a new editable draft is created.'
        }
        confirmLabel="Create new version"
        onConfirm={revise}
        pending={busy === 'revise'}
      />
      <ConfirmDialog
        open={confirm === 'delete'}
        onOpenChange={(o) => !o && setConfirm(null)}
        title="Delete this draft?"
        description="The draft quote is removed. This can't be undone."
        onConfirm={remove}
        pending={busy === 'delete'}
      />
      {s.version > 1 && <QuoteDiffDialog quoteId={s.id} open={comparing} onOpenChange={setComparing} />}
    </div>
  )
}

function TotalRow({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex justify-between gap-3">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="tabular-nums">{value}</dd>
    </div>
  )
}

function QuoteDetailsCard({
  quote,
  draft,
  editable,
  onChange,
}: {
  quote: QuoteDetailDto
  draft: DraftState
  editable: boolean
  onChange: (patch: Partial<DraftState>) => void
}) {
  const contacts = useListContacts({ companyId: quote.summary.companyId, pageSize: 100 }, { query: { enabled: editable } })
  const books = useListPriceBooks({ query: { enabled: editable, staleTime: 60_000 } })
  const templates = useListQuoteTemplates({ query: { enabled: editable, staleTime: 60_000 } })

  if (!editable) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>Details</CardTitle>
        </CardHeader>
        <CardContent className="space-y-3 text-sm">
          <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1.5">
            <dt className="text-muted-foreground">Recipient</dt>
            <dd className="min-w-0 truncate">{quote.contactName ? `${quote.contactName}${quote.contactEmail ? ` · ${quote.contactEmail}` : ''}` : '—'}</dd>
            <dt className="text-muted-foreground">Price book</dt>
            <dd>{quote.priceBookName}</dd>
            <dt className="text-muted-foreground">Valid until</dt>
            <dd>{formatDate(quote.summary.validUntil)}</dd>
          </dl>
          {quote.terms && (
            <div>
              <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Terms</p>
              <p className="mt-1 whitespace-pre-line text-xs text-muted-foreground">{quote.terms}</p>
            </div>
          )}
          {quote.notes && (
            <div>
              <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Notes</p>
              <p className="mt-1 whitespace-pre-line">{quote.notes}</p>
            </div>
          )}
        </CardContent>
      </Card>
    )
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Details</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <Field label="Title" htmlFor="quote-title" error={draft.title.trim() === '' ? 'Title is required' : undefined}>
          <Input id="quote-title" value={draft.title} maxLength={200} onChange={(e) => onChange({ title: e.target.value })} />
        </Field>
        <Field label="Recipient" htmlFor="quote-contact" hint="Receives the quote email and signing link.">
          <Select id="quote-contact" value={draft.contactId} onChange={(e) => onChange({ contactId: e.target.value })}>
            <option value="">No recipient</option>
            {contacts.data?.items.map((c) => (
              <option key={c.id} value={c.id}>
                {c.fullName}
                {c.email ? ` — ${c.email}` : ' (no email)'}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Valid until" htmlFor="quote-valid">
          <Input id="quote-valid" type="date" value={draft.validUntil} onChange={(e) => onChange({ validUntil: e.target.value })} />
        </Field>
        <Field label="Price book" htmlFor="quote-book" hint="Changing it reprices every line.">
          <Select id="quote-book" value={draft.priceBookId} onChange={(e) => onChange({ priceBookId: e.target.value })}>
            {books.data
              ?.filter((b) => b.isActive)
              .map((b) => (
                <option key={b.id} value={b.id}>
                  {b.name}
                </option>
              ))}
          </Select>
        </Field>
        <Field label="Template" htmlFor="quote-template">
          <Select id="quote-template" value={draft.templateId} onChange={(e) => onChange({ templateId: e.target.value })}>
            <option value="">Workspace default branding</option>
            {templates.data?.map((t) => (
              <option key={t.id} value={t.id}>
                {t.name}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Terms" htmlFor="quote-terms">
          <Textarea id="quote-terms" rows={5} className="text-xs" value={draft.terms} maxLength={8000} onChange={(e) => onChange({ terms: e.target.value })} />
        </Field>
        <Field label="Notes for the customer" htmlFor="quote-notes">
          <Textarea id="quote-notes" rows={3} value={draft.notes} maxLength={4000} onChange={(e) => onChange({ notes: e.target.value })} />
        </Field>
      </CardContent>
    </Card>
  )
}

/** Human confirmation before anything is emailed to a customer. */
function SendDialog({
  open,
  quote,
  draftContactId,
  pending,
  onCancel,
  onConfirm,
}: {
  open: boolean
  quote: QuoteDetailDto
  draftContactId: string
  pending: boolean
  onCancel: () => void
  onConfirm: () => void
}) {
  const contacts = useListContacts({ companyId: quote.summary.companyId, pageSize: 100 }, { query: { enabled: open } })
  const recipient = contacts.data?.items.find((c) => c.id === draftContactId)
  const email = recipient?.email ?? (draftContactId === quote.contactId ? quote.contactEmail : null)
  return (
    <Dialog open={open} onOpenChange={(o) => !o && onCancel()}>
      <DialogContent title={quote.summary.status === 'Sent' ? 'Resend this quote?' : 'Send this quote?'}>
        <div className="space-y-3 text-sm">
          <p>
            An email with a secure link to <strong>{quoteLabel(quote.summary.number, quote.summary.version)}</strong> will be sent to:
          </p>
          <p className={cn('rounded-md bg-muted px-3 py-2 font-medium', !email && 'text-destructive')}>
            {email ? `${recipient?.fullName ?? quote.contactName} <${email}>` : 'No recipient email — choose a contact with an email first.'}
          </p>
          <p className="text-muted-foreground">The customer can review, ask questions and accept online. Unsaved changes are saved first.</p>
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={onCancel}>
            Cancel
          </Button>
          <Button onClick={onConfirm} disabled={!email} loading={pending}>
            <Send aria-hidden /> Send email
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
