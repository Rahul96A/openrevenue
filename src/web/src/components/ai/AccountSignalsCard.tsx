import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { Lightbulb, RefreshCw, Sparkles, X } from 'lucide-react'
import { toast } from 'sonner'
import { dismissAccountSignal, runRenewalSignals, useListAccountSignals } from '@/api/generated/endpoints/account-signals/account-signals'
import { Button } from '@/components/ui/button'
import { Badge, Card, CardContent, CardDescription, CardHeader, CardTitle, ErrorState, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { relativeTime } from '@/lib/format'
import { ROLES } from '@/lib/roles'

const KIND: Record<string, { label: string; tone: 'accent' | 'success' | 'danger' }> = {
  RenewalSoon: { label: 'Renewal soon', tone: 'accent' },
  SeatGrowth: { label: 'Seat growth', tone: 'success' },
  PaymentIssues: { label: 'Payment issues', tone: 'danger' },
}

/** Renewal & expansion signals with the AI brief and suggested next action (nightly job). */
export function AccountSignalsCard({ companyId, limit = 5 }: { companyId?: string; limit?: number }) {
  const { hasRole } = useAuth()
  const queryClient = useQueryClient()
  const query = useListAccountSignals(companyId ? { companyId } : undefined)
  const [running, setRunning] = useState(false)

  if (companyId && query.data?.length === 0) return null

  return (
    <Card>
      <CardHeader className="flex-row items-start justify-between gap-2">
        <div>
          <CardTitle className="flex items-center gap-2">
            <Lightbulb className="size-4 text-accent" aria-hidden /> {companyId ? 'Account signal' : 'Renewal & expansion signals'}
          </CardTitle>
          <CardDescription>AI briefs refreshed nightly — review before acting.</CardDescription>
        </div>
        {!companyId && hasRole(ROLES.Admin) && (
          <Button
            variant="ghost"
            size="icon"
            aria-label="Refresh signals now"
            title="Refresh signals now"
            disabled={running}
            onClick={async () => {
              setRunning(true)
              try {
                const r = await runRenewalSignals()
                await invalidateApi(queryClient, '/api/signals')
                toast.success(r.budgetReached ? 'AI budget reached — some accounts were skipped.' : `${r.briefed} account briefs refreshed`)
              } catch (error) {
                toast.error(problemMessage(error))
              } finally {
                setRunning(false)
              }
            }}
          >
            <RefreshCw className={running ? 'animate-spin' : undefined} />
          </Button>
        )}
      </CardHeader>
      <CardContent className="space-y-3">
        {query.isError ? (
          <ErrorState message="Could not load signals." onRetry={() => void query.refetch()} />
        ) : query.isPending ? (
          <Skeleton className="h-24 w-full" />
        ) : query.data.length === 0 ? (
          <p className="text-sm text-muted-foreground">No accounts flagged. Signals appear for renewals within 90 days, seat growth and overdue invoices.</p>
        ) : (
          query.data.slice(0, limit).map((s) => (
            <div key={s.id} className="rounded-lg border p-3 text-sm">
              <div className="flex items-start justify-between gap-2">
                <div className="min-w-0">
                  {!companyId && (
                    <Link to="/companies/$companyId" params={{ companyId: s.companyId }} className="font-medium hover:underline">
                      {s.companyName}
                    </Link>
                  )}
                  <div className="mt-1 flex flex-wrap gap-1">
                    {s.kinds.map((k) => (
                      <Badge key={k} tone={KIND[k]?.tone ?? 'neutral'}>
                        {KIND[k]?.label ?? k}
                      </Badge>
                    ))}
                  </div>
                </div>
                <Button
                  variant="ghost"
                  size="icon"
                  className="size-7"
                  aria-label={`Dismiss signal for ${s.companyName}`}
                  onClick={async () => {
                    try {
                      await dismissAccountSignal(s.id)
                      await invalidateApi(queryClient, '/api/signals')
                    } catch (error) {
                      toast.error(problemMessage(error))
                    }
                  }}
                >
                  <X />
                </Button>
              </div>
              <p className="mt-2 leading-relaxed">{s.brief}</p>
              <p className="mt-1.5 flex items-start gap-1.5 text-xs">
                <Sparkles className="mt-0.5 size-3 shrink-0 text-accent" aria-hidden />
                <span>
                  <strong className="font-medium">Next action:</strong> {s.nextAction}
                </span>
              </p>
              <p className="mt-1 text-[11px] text-muted-foreground">
                {s.ownerName ? `${s.ownerName} · ` : ''}updated {relativeTime(s.generatedAt)}
              </p>
            </div>
          ))
        )}
      </CardContent>
    </Card>
  )
}
