import { Link } from '@tanstack/react-router'
import { ArrowRight, Inbox, ShieldAlert } from 'lucide-react'
import { useListPendingApprovals } from '@/api/generated/endpoints/quotes/quotes'
import { Button } from '@/components/ui/button'
import { PageHeader } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { quoteLabel } from '@/lib/cpq'
import { formatMoney, relativeTime } from '@/lib/format'
import { ROLE_LABELS } from '@/lib/roles'

/** Approval inbox: steps waiting on the signed-in user's role. Decisions happen on the quote, with full context. */
export function ApprovalsPage() {
  const query = useListPendingApprovals({ query: { refetchInterval: 30_000 } })

  return (
    <div className="mx-auto max-w-5xl space-y-5">
      <PageHeader title="Approvals" description="Quotes outside discount guardrails that need your decision." />

      {query.isPending ? (
        <div className="space-y-3">
          {[0, 1, 2].map((i) => (
            <Skeleton key={i} className="h-28 w-full" />
          ))}
        </div>
      ) : query.isError ? (
        <ErrorState message="Could not load approvals." onRetry={() => void query.refetch()} />
      ) : query.data.length === 0 ? (
        <EmptyState icon={<Inbox />} title="Nothing waiting on you" description="New approval requests appear here and arrive by email." />
      ) : (
        <ul className="space-y-3">
          {query.data.map((a) => (
            <li key={a.approvalId}>
              <Card className="flex flex-col gap-4 p-4 sm:flex-row sm:items-center sm:justify-between">
                <div className="min-w-0 space-y-1.5">
                  <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
                    <span className="font-mono">{quoteLabel(a.number, a.version)}</span>
                    <Badge tone="warning">
                      <ShieldAlert className="size-3" aria-hidden /> Step {a.step} · {ROLE_LABELS[a.approverRole] ?? a.approverRole}
                    </Badge>
                    {a.submittedAt && <span>submitted {relativeTime(a.submittedAt)}</span>}
                  </div>
                  <p className="truncate font-medium">{a.title}</p>
                  <p className="text-sm text-muted-foreground">
                    {a.companyName} · owner {a.requestedBy ?? 'unassigned'}
                  </p>
                  <p className="text-sm">{a.reason}</p>
                </div>
                <div className="flex shrink-0 items-center gap-4 sm:flex-col sm:items-end">
                  <div className="text-right">
                    <p className="text-lg font-semibold tabular-nums">{formatMoney(a.total, a.currency)}</p>
                    <p className="text-xs text-muted-foreground">up to {a.maxDiscountPercent}% discount</p>
                  </div>
                  <Button asChild>
                    <Link to="/quotes/$quoteId" params={{ quoteId: a.quoteId }}>
                      Review <ArrowRight aria-hidden />
                    </Link>
                  </Button>
                </div>
              </Card>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
