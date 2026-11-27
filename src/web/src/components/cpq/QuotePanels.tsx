import { useState } from 'react'
import { AlertOctagon, ArrowRight, CheckCircle2, Circle, Clock, ShieldAlert, ShieldCheck, XCircle } from 'lucide-react'
import { useGetQuoteDiff } from '@/api/generated/endpoints/quotes/quotes'
import type { GuardrailEvaluationDto, QuoteApprovalDto } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Textarea } from '@/components/ui/form'
import { ErrorState, Skeleton } from '@/components/ui/primitives'
import { formatDateTime, formatMoney } from '@/lib/format'
import { ROLE_LABELS } from '@/lib/roles'
import { cn } from '@/lib/utils'

/** Live guardrail status: hard-limit violations, required approvals, or "within guardrails". */
export function GuardrailPanel({ guardrails, hasLines, live }: { guardrails: GuardrailEvaluationDto; hasLines: boolean; live: boolean }) {
  if (!hasLines) return null
  if (guardrails.violations.length > 0) {
    return (
      <div role="alert" className="flex gap-3 rounded-lg border border-destructive/40 bg-destructive/5 p-3 text-sm">
        <AlertOctagon className="mt-0.5 size-4 shrink-0 text-destructive" aria-hidden />
        <div>
          <p className="font-medium text-destructive">Blocked by a discount guardrail</p>
          <ul className="mt-1 list-disc pl-4 text-muted-foreground">
            {guardrails.violations.map((v) => (
              <li key={v.ruleName}>{v.message}</li>
            ))}
          </ul>
          <p className="mt-1 text-xs text-muted-foreground">Lower the discount to submit or send this quote.</p>
        </div>
      </div>
    )
  }
  if (guardrails.requiredApprovals.length > 0) {
    return (
      <div className="flex gap-3 rounded-lg border border-warning/50 bg-warning/10 p-3 text-sm" aria-live="polite">
        <ShieldAlert className="mt-0.5 size-4 shrink-0 text-accent-foreground dark:text-warning" aria-hidden />
        <div className="min-w-0">
          <p className="font-medium">Approval required before sending</p>
          <ol className="mt-1 space-y-1 text-muted-foreground">
            {guardrails.requiredApprovals.map((a) => (
              <li key={`${a.step}-${a.approverRole}`}>
                <span className="font-medium text-foreground">
                  Step {a.step}: {ROLE_LABELS[a.approverRole] ?? a.approverRole}
                </span>{' '}
                — {a.reasons.join('; ')}
              </li>
            ))}
          </ol>
        </div>
      </div>
    )
  }
  return (
    <div className="flex items-center gap-2 rounded-lg border border-success/30 bg-success/10 px-3 py-2 text-sm" aria-live="polite">
      <ShieldCheck className="size-4 text-success" aria-hidden />
      <span>
        Within discount guardrails — no approval needed{live ? '' : '.'}
        {live && <span className="text-muted-foreground"> (live check)</span>}
      </span>
    </div>
  )
}

const APPROVAL_ICON = {
  Waiting: { icon: Circle, className: 'text-muted-foreground', label: 'Waiting' },
  Pending: { icon: Clock, className: 'text-accent-foreground dark:text-warning', label: 'Pending' },
  Approved: { icon: CheckCircle2, className: 'text-success', label: 'Approved' },
  Rejected: { icon: XCircle, className: 'text-destructive', label: 'Rejected' },
  Cancelled: { icon: Circle, className: 'text-muted-foreground', label: 'Cancelled' },
} as const

/** Approval steps with approve/reject for users who can decide the active step. */
export function ApprovalSteps({
  approvals,
  onDecide,
}: {
  approvals: QuoteApprovalDto[]
  onDecide: (approval: QuoteApprovalDto, approve: boolean, comment: string | null) => Promise<void>
}) {
  const [deciding, setDeciding] = useState<{ approval: QuoteApprovalDto; approve: boolean } | null>(null)
  if (approvals.length === 0) return null

  return (
    <section aria-label="Approvals" className="rounded-lg border bg-card p-3">
      <h2 className="mb-2 text-sm font-semibold">Approvals</h2>
      <ol className="space-y-2">
        {approvals.map((a) => {
          const meta = APPROVAL_ICON[a.status]
          return (
            <li key={a.id} className="flex flex-col gap-2 rounded-md bg-muted/40 p-2.5 sm:flex-row sm:items-start sm:justify-between">
              <div className="flex min-w-0 gap-2.5">
                <meta.icon className={cn('mt-0.5 size-4 shrink-0', meta.className)} aria-hidden />
                <div className="min-w-0 text-sm">
                  <p className="font-medium">
                    Step {a.step} · {ROLE_LABELS[a.approverRole] ?? a.approverRole} <span className="font-normal text-muted-foreground">— {meta.label}</span>
                  </p>
                  <p className="text-xs text-muted-foreground">{a.reason}</p>
                  {a.decidedByName && (
                    <p className="mt-1 text-xs">
                      {a.decidedByName} · {formatDateTime(a.decidedAt)}
                      {a.comment && <span className="mt-0.5 block italic text-muted-foreground">“{a.comment}”</span>}
                    </p>
                  )}
                </div>
              </div>
              {a.canDecide && (
                <div className="flex shrink-0 gap-2">
                  <Button size="sm" variant="outline" onClick={() => setDeciding({ approval: a, approve: false })}>
                    Reject
                  </Button>
                  <Button size="sm" onClick={() => setDeciding({ approval: a, approve: true })}>
                    Approve
                  </Button>
                </div>
              )}
            </li>
          )
        })}
      </ol>
      <DecisionDialog
        state={deciding}
        onClose={() => setDeciding(null)}
        onConfirm={async (comment) => {
          if (!deciding) return
          await onDecide(deciding.approval, deciding.approve, comment)
          setDeciding(null)
        }}
      />
    </section>
  )
}

function DecisionDialog({
  state,
  onClose,
  onConfirm,
}: {
  state: { approval: QuoteApprovalDto; approve: boolean } | null
  onClose: () => void
  onConfirm: (comment: string | null) => Promise<void>
}) {
  return (
    <Dialog open={state !== null} onOpenChange={(open) => !open && onClose()}>
      {state && (
        <DialogContent
          title={state.approve ? 'Approve this quote?' : 'Reject this quote?'}
          description={state.approve ? 'The rep is notified and can send the quote once every step is approved.' : 'The rep is notified with your comment and can revise the quote.'}
        >
          <DecisionForm approve={state.approve} onCancel={onClose} onConfirm={onConfirm} />
        </DialogContent>
      )}
    </Dialog>
  )
}

function DecisionForm({ approve, onCancel, onConfirm }: { approve: boolean; onCancel: () => void; onConfirm: (comment: string | null) => Promise<void> }) {
  const [comment, setComment] = useState('')
  const [pending, setPending] = useState(false)
  const missing = !approve && comment.trim() === ''
  return (
    <form
      onSubmit={async (e) => {
        e.preventDefault()
        if (missing) return
        setPending(true)
        try {
          await onConfirm(comment.trim() || null)
        } finally {
          setPending(false)
        }
      }}
      className="space-y-4"
    >
      <Field label={approve ? 'Comment (optional)' : 'What should change?'} htmlFor="decision-comment" hint={approve ? undefined : 'Required — shared with the rep.'}>
        <Textarea id="decision-comment" rows={3} maxLength={2000} value={comment} onChange={(e) => setComment(e.target.value)} autoFocus />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onCancel}>
          Cancel
        </Button>
        <Button type="submit" variant={approve ? 'default' : 'destructive'} disabled={missing} loading={pending}>
          {approve ? 'Approve' : 'Reject'}
        </Button>
      </DialogFooter>
    </form>
  )
}

/** Version comparison: header fields and line changes between this version and the previous one. */
export function QuoteDiffDialog({ quoteId, open, onOpenChange }: { quoteId: string; open: boolean; onOpenChange: (open: boolean) => void }) {
  const diff = useGetQuoteDiff(quoteId, undefined, { query: { enabled: open } })
  const d = diff.data
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title={d ? `Changes from v${d.fromVersion} to v${d.toVersion}` : 'Compare versions'} className="max-w-2xl">
        {diff.isPending ? (
          <Skeleton className="h-40 w-full" />
        ) : diff.isError ? (
          <ErrorState message="Could not compare versions." />
        ) : (
          d && (
            <div className="space-y-5 text-sm">
              <div className="flex items-center gap-3 rounded-lg bg-muted/50 p-3">
                <span className="text-muted-foreground">Total</span>
                <span className="tabular-nums line-through decoration-muted-foreground/60">{formatMoney(d.fromTotal, d.currency)}</span>
                <ArrowRight className="size-4 text-muted-foreground" aria-hidden />
                <span className="font-semibold tabular-nums">{formatMoney(d.toTotal, d.currency)}</span>
              </div>

              <section>
                <h3 className="mb-2 font-medium">Line items</h3>
                {d.lineChanges.length === 0 ? (
                  <p className="text-muted-foreground">No line changes.</p>
                ) : (
                  <ul className="divide-y rounded-lg border">
                    {d.lineChanges.map((c) => (
                      <li key={`${c.change}-${c.sku}`} className="flex flex-wrap items-center justify-between gap-2 p-2.5">
                        <span className="flex items-center gap-2">
                          <span
                            className={cn(
                              'rounded px-1.5 py-0.5 text-[11px] font-semibold uppercase',
                              c.change === 'Added' && 'bg-success/15 text-success',
                              c.change === 'Removed' && 'bg-destructive/15 text-destructive',
                              c.change === 'Changed' && 'bg-warning/20 text-accent-foreground dark:text-warning',
                            )}
                          >
                            {c.change}
                          </span>
                          <span className="font-medium">{c.name}</span>
                        </span>
                        <span className="text-xs text-muted-foreground tabular-nums">
                          {c.change === 'Changed' && (
                            <>
                              qty {c.fromQuantity} → {c.toQuantity} · discount {c.fromDiscountPercent}% → {c.toDiscountPercent}% ·{' '}
                            </>
                          )}
                          {c.fromAnnualizedAmount != null && formatMoney(c.fromAnnualizedAmount, d.currency)}
                          {c.fromAnnualizedAmount != null && c.toAnnualizedAmount != null && ' → '}
                          {c.toAnnualizedAmount != null && formatMoney(c.toAnnualizedAmount, d.currency)}
                        </span>
                      </li>
                    ))}
                  </ul>
                )}
              </section>

              {d.headerChanges.length > 0 && (
                <section>
                  <h3 className="mb-2 font-medium">Details</h3>
                  <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1.5">
                    {d.headerChanges.map((h) => (
                      <div key={h.field} className="contents">
                        <dt className="text-muted-foreground">{h.field}</dt>
                        <dd>
                          <span className="text-muted-foreground line-through">{h.from ?? '—'}</span> → {h.to ?? '—'}
                        </dd>
                      </div>
                    ))}
                  </dl>
                </section>
              )}
            </div>
          )
        )}
      </DialogContent>
    </Dialog>
  )
}
