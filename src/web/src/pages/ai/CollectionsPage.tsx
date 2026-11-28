import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { Inbox, PlayCircle, Send, Sparkles, X } from 'lucide-react'
import { toast } from 'sonner'
import { dismissCollectionDraft, runCollections, sendCollectionDraft, useListCollectionDrafts } from '@/api/generated/endpoints/collections/collections'
import type { CollectionDraftDto, DunningTone } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/dialog'
import { Field, PageHeader, Textarea } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { formatAmount, invoiceNumber } from '@/lib/billing'
import { formatDateTime, plural } from '@/lib/format'
import { cn } from '@/lib/utils'

const TONE: Record<DunningTone, { label: string; tone: 'neutral' | 'warning' | 'danger' }> = {
  Friendly: { label: 'Friendly reminder', tone: 'neutral' },
  Firm: { label: 'Firm', tone: 'warning' },
  Final: { label: 'Final notice', tone: 'danger' },
}

export function CollectionsPage() {
  const queryClient = useQueryClient()
  const [tab, setTab] = useState<'pending' | 'history'>('pending')
  const [running, setRunning] = useState(false)
  const query = useListCollectionDrafts(undefined, { query: { refetchInterval: 60_000 } })
  const drafts = query.data ?? []
  const pending = drafts.filter((d) => d.status === 'Pending')
  const history = drafts.filter((d) => d.status !== 'Pending')

  const run = async () => {
    setRunning(true)
    try {
      const r = await runCollections()
      await invalidateApi(queryClient, '/api/collections')
      if (r.budgetReached) toast.warning('AI budget reached — some invoices were not drafted.')
      else toast.success(r.drafted > 0 ? `${plural(r.drafted, 'reminder')} drafted for review` : 'No new overdue invoices need a reminder right now')
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setRunning(false)
    }
  }

  return (
    <div className="mx-auto max-w-5xl space-y-5">
      <PageHeader
        title="Collections inbox"
        description="The Collections Agent ranks overdue invoices by amount × days overdue × payment risk and drafts reminders with an escalating tone. Nothing is sent until you approve it."
        actions={
          <Button variant="outline" onClick={() => void run()} loading={running} title="Runs the daily Collections Agent now">
            <PlayCircle aria-hidden /> Draft reminders now
          </Button>
        }
      />

      <div role="tablist" aria-label="Collections" className="flex gap-1 border-b">
        {(
          [
            ['pending', `Awaiting approval (${pending.length})`],
            ['history', `Sent & dismissed (${history.length})`],
          ] as const
        ).map(([value, label]) => (
          <button
            key={value}
            role="tab"
            type="button"
            aria-selected={tab === value}
            onClick={() => setTab(value)}
            className={cn('-mb-px border-b-2 px-3 py-2 text-sm font-medium', tab === value ? 'border-primary text-foreground' : 'border-transparent text-muted-foreground hover:text-foreground')}
          >
            {label}
          </button>
        ))}
      </div>

      {query.isError ? (
        <ErrorState message="Could not load the collections inbox." onRetry={() => void query.refetch()} />
      ) : query.isPending ? (
        <div className="space-y-3">
          <Skeleton className="h-48 w-full" />
          <Skeleton className="h-48 w-full" />
        </div>
      ) : tab === 'pending' ? (
        pending.length === 0 ? (
          <EmptyState icon={<Inbox />} title="Nothing waiting for approval" description="New drafts appear after the daily run, or click Draft reminders now." />
        ) : (
          <ol className="space-y-4">
            {pending.map((d, i) => (
              <li key={d.id}>
                <DraftCard draft={d} rank={i + 1} />
              </li>
            ))}
          </ol>
        )
      ) : history.length === 0 ? (
        <EmptyState icon={<Inbox />} title="No reminders sent yet" />
      ) : (
        <Card className="divide-y">
          {history.map((d) => (
            <div key={d.id} className="flex flex-wrap items-center justify-between gap-3 px-4 py-3 text-sm">
              <div className="min-w-0">
                <p className="truncate font-medium">{d.subject}</p>
                <p className="text-xs text-muted-foreground">
                  {d.companyName} · {invoiceNumber(d.invoiceNumber)} · {d.status === 'Sent' ? `sent${d.editedByReviewer ? ' (edited)' : ''}` : 'dismissed'} by {d.reviewedByName} {formatDateTime(d.reviewedAt)}
                </p>
              </div>
              <Badge tone={d.status === 'Sent' ? 'success' : 'neutral'}>{d.status}</Badge>
            </div>
          ))}
        </Card>
      )}
    </div>
  )
}

function DraftCard({ draft, rank }: { draft: CollectionDraftDto; rank: number }) {
  const queryClient = useQueryClient()
  const [subject, setSubject] = useState(draft.subject)
  const [body, setBody] = useState(draft.body)
  const [confirming, setConfirming] = useState(false)
  const [busy, setBusy] = useState<'send' | 'dismiss' | null>(null)
  const edited = subject !== draft.subject || body !== draft.body

  const act = async (kind: 'send' | 'dismiss') => {
    setBusy(kind)
    try {
      if (kind === 'send') {
        await sendCollectionDraft(draft.id, { subject, body })
        toast.success(`Reminder sent to ${draft.toEmail}`)
      } else {
        await dismissCollectionDraft(draft.id)
        toast.success('Draft dismissed')
      }
      setConfirming(false)
      await invalidateApi(queryClient, '/api/collections', '/api/invoices', '/api/activities')
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setBusy(null)
    }
  }

  return (
    <Card className="overflow-hidden">
      <div className="flex flex-wrap items-start justify-between gap-3 border-b bg-muted/30 px-4 py-3">
        <div className="min-w-0">
          <p className="text-xs text-muted-foreground">Priority #{rank}</p>
          <p className="font-medium">
            <Link to="/invoices/$invoiceId" params={{ invoiceId: draft.invoiceId }} className="hover:underline">
              {invoiceNumber(draft.invoiceNumber)}
            </Link>{' '}
            · {draft.companyName}
          </p>
          <p className="text-sm text-muted-foreground">
            {formatAmount(draft.amountDue, draft.currency)} · {draft.daysOverdue} days overdue · risk ×{draft.riskFactor}
          </p>
        </div>
        <Badge tone={TONE[draft.tone].tone}>{TONE[draft.tone].label}</Badge>
      </div>
      <div className="space-y-3 p-4">
        <p className="flex items-start gap-1.5 text-xs text-muted-foreground">
          <Sparkles className="mt-0.5 size-3 shrink-0 text-accent" aria-hidden />
          <span>
            <strong className="font-medium text-foreground">AI suggestion — review before sending.</strong> Why it's ranked here: {draft.reasoning}
          </span>
        </p>
        <Field label={`To ${draft.toName ?? ''} <${draft.toEmail}>`} htmlFor={`subject-${draft.id}`}>
          <Input id={`subject-${draft.id}`} value={subject} maxLength={300} onChange={(e) => setSubject(e.target.value)} />
        </Field>
        <Field label="Message" htmlFor={`body-${draft.id}`} hint="{{payment_link}} is replaced with a secure card-payment link when sent.">
          <Textarea id={`body-${draft.id}`} rows={8} value={body} maxLength={8000} onChange={(e) => setBody(e.target.value)} />
        </Field>
        <div className="flex flex-wrap justify-end gap-2">
          <Button variant="ghost" onClick={() => void act('dismiss')} loading={busy === 'dismiss'}>
            <X aria-hidden /> Dismiss
          </Button>
          <Button onClick={() => setConfirming(true)} disabled={!subject.trim() || !body.trim()}>
            <Send aria-hidden /> {edited ? 'Send edited reminder' : 'Approve & send'}
          </Button>
        </div>
      </div>
      <ConfirmDialog
        open={confirming}
        onOpenChange={setConfirming}
        title={`Send this reminder to ${draft.toEmail}?`}
        description={`A real email about ${invoiceNumber(draft.invoiceNumber)} goes to the customer, with a payment link for ${formatAmount(draft.amountDue, draft.currency)}.`}
        confirmLabel="Send reminder"
        pending={busy === 'send'}
        onConfirm={() => void act('send')}
      />
    </Card>
  )
}
