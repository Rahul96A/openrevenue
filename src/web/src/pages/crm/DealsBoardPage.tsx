import { useEffect, useMemo, useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import {
  DndContext,
  DragOverlay,
  KeyboardSensor,
  PointerSensor,
  useDraggable,
  useDroppable,
  useSensor,
  useSensors,
  type Announcements,
  type DragEndEvent,
  type DragStartEvent,
} from '@dnd-kit/core'
import { CalendarDays, GripVertical, Plus, Search } from 'lucide-react'
import { toast } from 'sonner'
import { getGetDealBoardQueryKey, moveDeal, useGetDealBoard } from '@/api/generated/endpoints/deals/deals'
import type { DealBoardDto, DealStage, DealSummaryDto } from '@/api/generated/model'
import { DealFormDialog } from '@/components/crm/DealFormDialog'
import { LostReasonDialog } from '@/components/crm/LostReasonDialog'
import { OwnerSelect } from '@/components/crm/pickers'
import { Button } from '@/components/ui/button'
import { PageHeader } from '@/components/ui/form'
import { useDebounced } from '@/lib/hooks'
import { ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { stageMeta, STAGES } from '@/lib/crm'
import { formatCompactMoney, formatDate, formatMoney } from '@/lib/format'
import { cn, initials } from '@/lib/utils'

export interface DealsSearch {
  owner?: string
  search?: string
}

/** Moves a card between columns in the cached board and recomputes column totals. */
function moveInBoard(board: DealBoardDto, dealId: string, stage: DealStage): DealBoardDto {
  const deal = board.columns.flatMap((c) => c.deals).find((d) => d.id === dealId)
  if (!deal) return board
  const moved: DealSummaryDto = { ...deal, stage, probability: stageMeta(stage).probability, isOverdue: deal.isOverdue && !stageMeta(stage).closed }
  return {
    ...board,
    columns: board.columns.map((column) => {
      const deals = column.stage === stage ? [moved, ...column.deals.filter((d) => d.id !== dealId)] : column.deals.filter((d) => d.id !== dealId)
      const total = deals.reduce((s, d) => s + d.amount, 0)
      return { ...column, deals, count: deals.length, totalAmount: total, weightedAmount: (total * column.probability) / 100 }
    }),
  }
}

export function DealsBoardPage({ search, onSearchChange }: { search: DealsSearch; onSearchChange: (next: DealsSearch) => void }) {
  const queryClient = useQueryClient()
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)
  const [creating, setCreating] = useState(false)
  const [activeDeal, setActiveDeal] = useState<DealSummaryDto | null>(null)
  const [pendingLost, setPendingLost] = useState<DealSummaryDto | null>(null)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const params = { ownerId: search.owner, search: search.search }
  const boardKey = getGetDealBoardQueryKey(params)
  const board = useGetDealBoard(params, { query: { placeholderData: (previous) => previous } })

  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }), useSensor(KeyboardSensor))

  const dealsById = useMemo(() => new Map((board.data?.columns ?? []).flatMap((c) => c.deals).map((d) => [d.id, d])), [board.data])

  const announcements: Announcements = {
    onDragStart: ({ active }) => `Picked up ${dealsById.get(String(active.id))?.name ?? 'deal'}.`,
    onDragOver: ({ over }) => (over ? `Over ${stageMeta(over.id as DealStage).label}.` : 'Not over a stage.'),
    onDragEnd: ({ active, over }) =>
      over ? `${dealsById.get(String(active.id))?.name ?? 'Deal'} dropped in ${stageMeta(over.id as DealStage).label}.` : 'Drag cancelled.',
    onDragCancel: () => 'Drag cancelled.',
  }

  const move = async (deal: DealSummaryDto, stage: DealStage, lostReason?: string) => {
    const previous = queryClient.getQueryData<DealBoardDto>(boardKey)
    if (previous) queryClient.setQueryData(boardKey, moveInBoard(previous, deal.id, stage))
    try {
      await moveDeal(deal.id, { stage, lostReason: lostReason ?? null })
      toast.success(`${deal.name} → ${stageMeta(stage).label}`)
    } catch (error) {
      if (previous) queryClient.setQueryData(boardKey, previous)
      toast.error(problemMessage(error))
    } finally {
      void invalidateApi(queryClient, '/api/deals', '/api/crm', '/api/companies', '/api/activities')
    }
  }

  const onDragStart = (event: DragStartEvent) => setActiveDeal(dealsById.get(String(event.active.id)) ?? null)

  const onDragEnd = ({ active, over }: DragEndEvent) => {
    setActiveDeal(null)
    const deal = dealsById.get(String(active.id))
    const stage = over?.id as DealStage | undefined
    if (!deal || !stage || stage === deal.stage) return
    if (stage === 'ClosedLost') setPendingLost(deal)
    else void move(deal, stage)
  }

  const open = board.data?.columns.filter((c) => !stageMeta(c.stage).closed) ?? []
  const openTotal = open.reduce((s, c) => s + c.totalAmount, 0)
  const weighted = open.reduce((s, c) => s + c.weightedAmount, 0)
  const currency = board.data?.currency ?? 'USD'

  return (
    <div className="space-y-5">
      <PageHeader
        title="Deals"
        description={
          board.data ? (
            <>
              Open pipeline <strong className="text-foreground">{formatMoney(openTotal, currency)}</strong> · weighted{' '}
              <strong className="text-foreground">{formatMoney(weighted, currency)}</strong> · drag cards between stages
            </>
          ) : (
            'Your pipeline by stage.'
          )
        }
        actions={
          <Button onClick={() => setCreating(true)}>
            <Plus aria-hidden /> New deal
          </Button>
        }
      />

      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1 sm:max-w-sm">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter deals" placeholder="Filter by deal or company" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <OwnerSelect aria-label="Owner" placeholder="All owners" className="sm:w-48" value={search.owner ?? ''} onChange={(e) => onSearchChange({ ...search, owner: e.target.value || undefined })} />
      </div>

      {board.isError ? (
        <ErrorState message="Could not load the pipeline." onRetry={() => void board.refetch()} />
      ) : board.isPending ? (
        <div className="flex gap-4 overflow-hidden">
          {STAGES.map((s) => (
            <Skeleton key={s.stage} className="h-[60dvh] w-72 shrink-0" />
          ))}
        </div>
      ) : (
        <DndContext sensors={sensors} onDragStart={onDragStart} onDragEnd={onDragEnd} onDragCancel={() => setActiveDeal(null)} accessibility={{ announcements }}>
          <div className="-mx-4 flex gap-4 overflow-x-auto px-4 pb-4 sm:-mx-6 sm:px-6 lg:-mx-8 lg:px-8">
            {board.data.columns.map((column) => (
              <BoardColumn key={column.stage} stage={column.stage} count={column.count} total={column.totalAmount} currency={currency}>
                {column.deals.map((deal) => (
                  <DealCard key={deal.id} deal={deal} dimmed={activeDeal?.id === deal.id} />
                ))}
              </BoardColumn>
            ))}
          </div>
          <DragOverlay dropAnimation={null}>{activeDeal ? <DealCardBody deal={activeDeal} lifted /> : null}</DragOverlay>
        </DndContext>
      )}

      <DealFormDialog open={creating} onOpenChange={setCreating} />
      <LostReasonDialog
        open={pendingLost !== null}
        dealName={pendingLost?.name}
        onCancel={() => setPendingLost(null)}
        onConfirm={(reason) => {
          const deal = pendingLost
          setPendingLost(null)
          if (deal) void move(deal, 'ClosedLost', reason)
        }}
      />
    </div>
  )
}

function BoardColumn({ stage, count, total, currency, children }: { stage: DealStage; count: number; total: number; currency: string; children: React.ReactNode }) {
  const { setNodeRef, isOver } = useDroppable({ id: stage })
  const meta = stageMeta(stage)
  return (
    <section
      ref={setNodeRef}
      aria-label={`${meta.label}: ${count} deals`}
      className={cn('flex w-72 shrink-0 flex-col rounded-xl border bg-muted/40 transition-colors', isOver && 'border-primary bg-secondary/60')}
    >
      <header className="flex items-center justify-between gap-2 border-b px-3 py-2.5">
        <h2 className="flex items-center gap-2 text-sm font-semibold">
          <span className={cn('size-2.5 rounded-full', meta.dot)} aria-hidden />
          {meta.label}
          <span className="rounded-full bg-card px-1.5 text-xs font-medium text-muted-foreground">{count}</span>
        </h2>
        <span className="text-xs font-medium text-muted-foreground tabular-nums">{formatCompactMoney(total, currency)}</span>
      </header>
      <div className="flex min-h-40 flex-1 flex-col gap-2 p-2">
        {children}
        {count === 0 && <p className="m-auto py-6 text-center text-xs text-muted-foreground">Drop deals here</p>}
      </div>
    </section>
  )
}

function DealCard({ deal, dimmed }: { deal: DealSummaryDto; dimmed: boolean }) {
  const { attributes, listeners, setNodeRef } = useDraggable({ id: deal.id })
  return (
    <div ref={setNodeRef} className={cn('touch-none', dimmed && 'opacity-40')} {...attributes} {...listeners} aria-roledescription="Draggable deal" aria-label={`${deal.name}, ${formatMoney(deal.amount, deal.currency)}`}>
      <DealCardBody deal={deal} />
    </div>
  )
}

function DealCardBody({ deal, lifted = false }: { deal: DealSummaryDto; lifted?: boolean }) {
  return (
    <article className={cn('group rounded-lg border bg-card p-3 shadow-xs transition-shadow hover:shadow-md', lifted && 'rotate-1 shadow-xl ring-2 ring-primary')}>
      <div className="flex items-start gap-1.5">
        <GripVertical className="mt-0.5 size-3.5 shrink-0 text-muted-foreground/60" aria-hidden />
        <div className="min-w-0 flex-1">
          <Link to="/deals/$dealId" params={{ dealId: deal.id }} className="line-clamp-2 text-sm font-medium leading-snug hover:underline" onPointerDown={(e) => e.stopPropagation()}>
            {deal.name}
          </Link>
          <p className="mt-0.5 truncate text-xs text-muted-foreground">{deal.companyName}</p>
        </div>
      </div>
      <div className="mt-3 flex items-center justify-between gap-2 text-xs">
        <span className="font-semibold tabular-nums">{formatMoney(deal.amount, deal.currency)}</span>
        <span className="flex items-center gap-2">
          {deal.closeDate && (
            <span className={cn('inline-flex items-center gap-1 text-muted-foreground', deal.isOverdue && 'font-medium text-destructive')} title={deal.isOverdue ? 'Close date has passed' : 'Expected close'}>
              <CalendarDays className="size-3" aria-hidden />
              {formatDate(deal.closeDate, { month: 'short', day: 'numeric' })}
            </span>
          )}
          {deal.ownerName && (
            <span className="grid size-6 place-items-center rounded-full bg-secondary text-[10px] font-semibold text-secondary-foreground" title={deal.ownerName}>
              {initials(deal.ownerName)}
            </span>
          )}
        </span>
      </div>
    </article>
  )
}
