import { useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Check, Pencil, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import { deleteDeal, moveDeal, useGetDeal } from '@/api/generated/endpoints/deals/deals'
import type { DealStage } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ActivityTimeline } from '@/components/crm/ActivityTimeline'
import { DealFormDialog } from '@/components/crm/DealFormDialog'
import { LostReasonDialog } from '@/components/crm/LostReasonDialog'
import { StageBadge } from '@/components/crm/pickers'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/dialog'
import { Card, CardContent, CardHeader, CardTitle, ErrorState } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { STAGES, stageMeta } from '@/lib/crm'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { DetailSkeleton, Row, Stat } from './CompanyDetailPage'

export function DealDetailPage({ dealId }: { dealId: string }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const query = useGetDeal(dealId)
  const [editing, setEditing] = useState(false)
  const [askLost, setAskLost] = useState(false)
  const [moving, setMoving] = useState<DealStage | null>(null)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [deleting, setDeleting] = useState(false)

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this deal." onRetry={() => void query.refetch()} />
  if (query.isPending) return <DetailSkeleton />

  const detail = query.data
  const deal = detail.deal

  const move = async (stage: DealStage, lostReason?: string) => {
    setMoving(stage)
    try {
      await moveDeal(deal.id, { stage, lostReason: lostReason ?? null })
      await invalidateApi(queryClient, '/api/deals', '/api/activities', '/api/crm', '/api/companies')
      toast.success(`Moved to ${stageMeta(stage).label}`)
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setMoving(null)
    }
  }

  const remove = async () => {
    setDeleting(true)
    try {
      await deleteDeal(deal.id)
      await invalidateApi(queryClient, '/api/deals', '/api/companies', '/api/crm', '/api/search')
      toast.success('Deal deleted')
      await navigate({ to: '/deals' })
    } catch (error) {
      toast.error(problemMessage(error))
      setConfirmDelete(false)
    } finally {
      setDeleting(false)
    }
  }

  const currentIndex = STAGES.findIndex((s) => s.stage === deal.stage)

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/deals" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Pipeline
      </Link>

      <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <h1 className="text-2xl font-semibold tracking-tight">{deal.name}</h1>
          <div className="mt-2 flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
            <StageBadge stage={deal.stage} />
            <Link to="/companies/$companyId" params={{ companyId: deal.companyId }} className="text-primary hover:underline">
              {deal.companyName}
            </Link>
            <span>Owner: {deal.ownerName ?? 'Unassigned'}</span>
          </div>
        </div>
        <div className="flex gap-2">
          <Button variant="outline" onClick={() => setEditing(true)}>
            <Pencil aria-hidden /> Edit
          </Button>
          <Button variant="outline" onClick={() => setConfirmDelete(true)} aria-label="Delete deal" disabled={deal.stage === 'ClosedWon'} title={deal.stage === 'ClosedWon' ? 'Won deals anchor revenue history' : undefined}>
            <Trash2 aria-hidden />
          </Button>
        </div>
      </div>

      {/* Stage stepper — the accessible, click-based alternative to dragging on the board. */}
      <nav aria-label="Deal stage">
        <ol className="grid grid-cols-2 gap-1.5 sm:grid-cols-3 lg:grid-cols-6">
          {STAGES.map((s, index) => {
            const current = s.stage === deal.stage
            const passed = !stageMeta(deal.stage).closed ? index < currentIndex : s.stage !== deal.stage && index < 4
            return (
              <li key={s.stage}>
                <button
                  type="button"
                  aria-current={current ? 'step' : undefined}
                  disabled={current || moving !== null}
                  onClick={() => (s.stage === 'ClosedLost' ? setAskLost(true) : void move(s.stage))}
                  className={cn(
                    'flex w-full items-center justify-center gap-1.5 rounded-md border px-2 py-2 text-xs font-medium transition-colors',
                    current && s.stage === 'ClosedLost' && 'border-destructive bg-destructive/10 text-destructive',
                    current && s.stage !== 'ClosedLost' && 'border-primary bg-primary text-primary-foreground',
                    !current && passed && 'bg-secondary text-secondary-foreground',
                    !current && 'hover:bg-muted disabled:opacity-60',
                  )}
                >
                  {passed && !current && <Check className="size-3" aria-hidden />}
                  {moving === s.stage ? 'Moving…' : s.label}
                </button>
              </li>
            )
          })}
        </ol>
      </nav>

      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        <Stat label="Amount" value={formatMoney(deal.amount, deal.currency)} />
        <Stat label="Probability" value={`${deal.probability}%`} />
        <Stat label="Weighted" value={formatMoney((deal.amount * deal.probability) / 100, deal.currency)} />
        <Stat label={detail.closedAt ? 'Closed' : 'Expected close'} value={formatDate(detail.closedAt ?? deal.closeDate)} />
      </dl>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.3fr)]">
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Details</CardTitle>
            </CardHeader>
            <CardContent>
              <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2 text-sm">
                <dt className="text-muted-foreground">Primary contact</dt>
                <dd>
                  {deal.primaryContactId ? (
                    <Link to="/contacts/$contactId" params={{ contactId: deal.primaryContactId }} className="text-primary hover:underline">
                      {deal.primaryContactName}
                    </Link>
                  ) : (
                    '—'
                  )}
                </dd>
                <Row label="Currency" value={deal.currency} />
                <Row label="In stage since" value={formatDateTime(deal.stageChangedAt)} />
                <Row label="Created" value={formatDate(detail.createdAt)} />
                {detail.lostReason && <Row label="Lost reason" value={detail.lostReason} />}
              </dl>
              {deal.isOverdue && (
                <p className="mt-4 rounded-md bg-destructive/10 px-3 py-2 text-sm text-destructive">The expected close date has passed — update it or move the deal.</p>
              )}
              {detail.description && <p className="mt-4 whitespace-pre-line text-sm text-muted-foreground">{detail.description}</p>}
            </CardContent>
          </Card>
          <Card>
            <CardHeader>
              <CardTitle>Quotes</CardTitle>
            </CardHeader>
            <CardContent>
              <p className="text-sm text-muted-foreground">Quotes for this deal will appear here once CPQ is enabled.</p>
            </CardContent>
          </Card>
        </div>

        <ActivityTimeline target={{ dealId: deal.id }} />
      </div>

      <DealFormDialog open={editing} onOpenChange={setEditing} deal={detail} />
      <LostReasonDialog
        open={askLost}
        dealName={deal.name}
        onCancel={() => setAskLost(false)}
        onConfirm={(reason) => {
          setAskLost(false)
          void move('ClosedLost', reason)
        }}
      />
      <ConfirmDialog
        open={confirmDelete}
        onOpenChange={setConfirmDelete}
        title="Delete this deal?"
        description="The deal is removed from the pipeline. Its timeline entries are kept on the company."
        onConfirm={() => void remove()}
        pending={deleting}
      />
    </div>
  )
}
