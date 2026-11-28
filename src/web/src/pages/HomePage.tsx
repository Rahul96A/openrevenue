import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { Building2, CheckSquare, Handshake, RotateCcw, Server, Target, TrendingUp, Trophy } from 'lucide-react'
import { toast } from 'sonner'
import { resetDemo } from '@/api/generated/endpoints/admin/admin'
import { useListMyTasks } from '@/api/generated/endpoints/activities/activities'
import { useGetCrmSummary } from '@/api/generated/endpoints/dashboard/dashboard'
import { useGetSystemInfo } from '@/api/generated/endpoints/system/system'
import { useGetCurrentTenant } from '@/api/generated/endpoints/tenant/tenant'
import { TaskCheckbox } from '@/components/crm/ActivityTimeline'
import { UpcomingRenewalsCard } from '@/components/cpq/ContractCards'
import { AccountSignalsCard } from '@/components/ai/AccountSignalsCard'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/dialog'
import { Badge, Card, CardContent, CardDescription, CardHeader, CardTitle, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { formatCompactMoney, formatPercent, plural } from '@/lib/format'
import { ROLE_LABELS, ROLES } from '@/lib/roles'
import { cn } from '@/lib/utils'

function greeting() {
  const hour = new Date().getHours()
  return hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening'
}

export function HomePage() {
  const { user, hasRole } = useAuth()
  const firstName = user?.displayName.split(' ')[0]
  const isStaff = hasRole(ROLES.Admin, ROLES.SalesRep, ROLES.Finance)

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">
          {greeting()}, {firstName}
        </h1>
        <p className="text-muted-foreground">{isStaff ? 'Here’s where your pipeline stands today.' : 'Welcome to your customer portal.'}</p>
      </div>

      {isStaff ? (
        <>
          <KpiRow />
          <div className="grid gap-5 lg:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)]">
            <MyTasks />
            <div className="space-y-5">
              <AccountSignalsCard />
              <UpcomingRenewalsCard />
              <WorkspaceCard />
              <PlatformCard />
            </div>
          </div>
        </>
      ) : (
        <Card>
          <CardHeader>
            <CardTitle>Your account</CardTitle>
            <CardDescription>Quotes, invoices and payments for {user?.tenantName} will appear here.</CardDescription>
          </CardHeader>
          <CardContent>
            <EmptyState title="Nothing to show yet" description="The customer portal (quotes, invoices, online payment) is being set up." />
          </CardContent>
        </Card>
      )}
    </div>
  )
}

function KpiRow() {
  const summary = useGetCrmSummary()
  if (summary.isError) return <ErrorState message="Could not load pipeline numbers." onRetry={() => void summary.refetch()} />
  const s = summary.data
  const tiles = [
    { label: 'Open pipeline', value: s && formatCompactMoney(s.openPipelineAmount, s.currency), hint: s && plural(s.openDealCount, 'open deal'), icon: Handshake },
    { label: 'Weighted forecast', value: s && formatCompactMoney(s.weightedPipelineAmount, s.currency), hint: 'Amount × stage probability', icon: Target },
    { label: 'Won this quarter', value: s && formatCompactMoney(s.wonThisQuarterAmount, s.currency), hint: s && plural(s.wonThisQuarterCount, 'deal'), icon: Trophy },
    { label: 'Win rate (90 days)', value: s && formatPercent(s.winRateLast90Days), hint: 'Won ÷ closed', icon: TrendingUp },
  ]
  return (
    <dl className="grid grid-cols-2 gap-3 lg:grid-cols-4">
      {tiles.map((tile) => (
        <div key={tile.label} className="rounded-xl border bg-card p-4">
          <dt className="flex items-center gap-2 text-xs font-medium text-muted-foreground">
            <tile.icon className="size-4 text-primary" aria-hidden /> {tile.label}
          </dt>
          <dd className="mt-2">
            {summary.isPending ? (
              <Skeleton className="h-7 w-24" />
            ) : (
              <>
                <span className="text-2xl font-semibold tabular-nums">{tile.value}</span>
                <span className="mt-0.5 block text-xs text-muted-foreground">{tile.hint}</span>
              </>
            )}
          </dd>
        </div>
      ))}
    </dl>
  )
}

function MyTasks() {
  const tasks = useListMyTasks()
  const summary = useGetCrmSummary()
  const overdue = summary.data?.myOverdueTaskCount ?? 0
  return (
    <Card>
      <CardHeader className="flex-row items-center justify-between">
        <div>
          <CardTitle className="flex items-center gap-2">
            <CheckSquare className="size-4 text-primary" aria-hidden /> My tasks
          </CardTitle>
          <CardDescription>Open tasks assigned to you, soonest first.</CardDescription>
        </div>
        {overdue > 0 && <Badge tone="danger">{overdue} overdue</Badge>}
      </CardHeader>
      <CardContent>
        {tasks.isPending ? (
          <div className="space-y-3">
            {[0, 1, 2, 3].map((i) => (
              <Skeleton key={i} className="h-10 w-full" />
            ))}
          </div>
        ) : tasks.isError ? (
          <ErrorState message="Could not load your tasks." onRetry={() => void tasks.refetch()} />
        ) : tasks.data.length === 0 ? (
          <EmptyState icon={<CheckSquare />} title="You’re all caught up" description="New tasks you create or are assigned will show up here." />
        ) : (
          <ul className="divide-y">
            {tasks.data.map((task) => (
              <li key={task.id} className={cn('py-2.5', task.isOverdue && 'bg-destructive/[0.03]')}>
                <TaskCheckbox task={task} showContext />
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  )
}

function WorkspaceCard() {
  const tenant = useGetCurrentTenant()
  const { user } = useAuth()
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <Building2 className="size-4 text-primary" aria-hidden /> Workspace
        </CardTitle>
      </CardHeader>
      <CardContent>
        {tenant.isPending ? (
          <Skeleton className="h-20 w-full" />
        ) : tenant.isError ? (
          <ErrorState message="Could not load workspace settings." onRetry={() => void tenant.refetch()} />
        ) : (
          <dl className="space-y-2 text-sm">
            <div className="flex justify-between gap-3">
              <dt className="text-muted-foreground">Name</dt>
              <dd className="font-medium">{tenant.data.name}</dd>
            </div>
            <div className="flex justify-between gap-3">
              <dt className="text-muted-foreground">Currency</dt>
              <dd className="font-medium">{tenant.data.defaultCurrency}</dd>
            </div>
            <div className="flex justify-between gap-3">
              <dt className="text-muted-foreground">Time zone</dt>
              <dd className="font-medium">{tenant.data.timeZone}</dd>
            </div>
            <div className="flex justify-between gap-3">
              <dt className="text-muted-foreground">Your role</dt>
              <dd className="flex gap-1">
                {user?.roles.map((r) => (
                  <Badge key={r} tone="primary">
                    {ROLE_LABELS[r] ?? r}
                  </Badge>
                ))}
              </dd>
            </div>
          </dl>
        )}
      </CardContent>
    </Card>
  )
}

function PlatformCard() {
  const system = useGetSystemInfo()
  const { hasRole } = useAuth()
  const queryClient = useQueryClient()
  const [confirm, setConfirm] = useState(false)
  const [resetting, setResetting] = useState(false)

  const reset = async () => {
    setResetting(true)
    try {
      const result = await resetDemo()
      await queryClient.invalidateQueries()
      toast.success(`Demo data reset: ${result.companies} companies, ${result.deals} deals, ${result.activities} activities`)
      setConfirm(false)
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setResetting(false)
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <Server className="size-4 text-primary" aria-hidden /> Platform
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        {system.isPending ? (
          <Skeleton className="h-12 w-full" />
        ) : system.isError ? (
          <ErrorState message="API unreachable." onRetry={() => void system.refetch()} />
        ) : (
          <dl className="space-y-2 text-sm">
            <div className="flex justify-between gap-3">
              <dt className="text-muted-foreground">Version · environment</dt>
              <dd className="font-medium">
                {system.data.version} · {system.data.environment}
              </dd>
            </div>
            <div className="flex justify-between gap-3">
              <dt className="text-muted-foreground">AI mode</dt>
              <dd>
                <Badge tone={system.data.aiMode === 'Mock' ? 'neutral' : 'accent'}>{system.data.aiMode}</Badge>
              </dd>
            </div>
          </dl>
        )}
        {hasRole(ROLES.Admin) && (
          <>
            <Button variant="outline" size="sm" onClick={() => setConfirm(true)}>
              <RotateCcw aria-hidden /> Reset demo data
            </Button>
            <ConfirmDialog
              open={confirm}
              onOpenChange={setConfirm}
              title="Reset demo data?"
              description="All companies, contacts, deals and activity in this demo workspace are replaced with the original seed. Users and settings are kept."
              confirmLabel="Reset data"
              onConfirm={() => void reset()}
              pending={resetting}
            />
          </>
        )}
        <p className="text-xs text-muted-foreground">
          Explore the API in the{' '}
          <Link to="/" onClick={(e) => { e.preventDefault(); window.open('/scalar', '_blank', 'noopener') }} className="text-primary hover:underline">
            API reference
          </Link>
          .
        </p>
      </CardContent>
    </Card>
  )
}
