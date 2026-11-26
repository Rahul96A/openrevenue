import { Building2, Server, ShieldCheck } from 'lucide-react'
import { useGetSystemInfo } from '@/api/generated/endpoints/system/system'
import { useGetCurrentTenant } from '@/api/generated/endpoints/tenant/tenant'
import { Badge, Card, CardContent, CardDescription, CardHeader, CardTitle, ErrorState, Skeleton } from '@/components/ui/primitives'
import { useAuth } from '@/lib/auth'
import { ROLE_LABELS } from '@/lib/roles'

function greeting() {
  const hour = new Date().getHours()
  return hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening'
}

export function HomePage() {
  const { user } = useAuth()
  const tenant = useGetCurrentTenant()
  const system = useGetSystemInfo()
  const firstName = user?.displayName.split(' ')[0]

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">
          {greeting()}, {firstName}
        </h1>
        <p className="text-muted-foreground">Here is your OpenRevenue workspace.</p>
      </div>

      <div className="grid gap-4 md:grid-cols-3">
        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2">
              <Building2 className="size-4 text-primary" aria-hidden /> Workspace
            </CardTitle>
            <CardDescription>Tenant settings used on quotes and invoices.</CardDescription>
          </CardHeader>
          <CardContent>
            {tenant.isPending ? (
              <div className="space-y-2" aria-label="Loading workspace">
                <Skeleton className="h-5 w-40" />
                <Skeleton className="h-4 w-28" />
              </div>
            ) : tenant.isError ? (
              <ErrorState message="Could not load workspace settings." onRetry={() => void tenant.refetch()} />
            ) : (
              <dl className="space-y-2 text-sm">
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">Name</dt>
                  <dd className="font-medium">{tenant.data.name}</dd>
                </div>
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">Currency</dt>
                  <dd className="font-medium">{tenant.data.defaultCurrency}</dd>
                </div>
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">Time zone</dt>
                  <dd className="font-medium">{tenant.data.timeZone}</dd>
                </div>
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">Brand color</dt>
                  <dd className="flex items-center gap-2 font-medium">
                    <span className="size-4 rounded border" style={{ backgroundColor: tenant.data.brandPrimaryColor }} aria-hidden />
                    {tenant.data.brandPrimaryColor}
                  </dd>
                </div>
              </dl>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2">
              <ShieldCheck className="size-4 text-primary" aria-hidden /> Your access
            </CardTitle>
            <CardDescription>Roles control which modules and actions you can use.</CardDescription>
          </CardHeader>
          <CardContent className="space-y-3 text-sm">
            <p className="text-muted-foreground">{user?.email}</p>
            <div className="flex flex-wrap gap-2">
              {user?.roles.map((role) => (
                <Badge key={role} tone="primary">
                  {ROLE_LABELS[role] ?? role}
                </Badge>
              ))}
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2">
              <Server className="size-4 text-primary" aria-hidden /> Platform
            </CardTitle>
            <CardDescription>Build and AI configuration.</CardDescription>
          </CardHeader>
          <CardContent>
            {system.isPending ? (
              <Skeleton className="h-16 w-full" />
            ) : system.isError ? (
              <ErrorState message="API unreachable." onRetry={() => void system.refetch()} />
            ) : (
              <dl className="space-y-2 text-sm">
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">Version</dt>
                  <dd className="font-medium">{system.data.version}</dd>
                </div>
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">Environment</dt>
                  <dd className="font-medium">{system.data.environment}</dd>
                </div>
                <div className="flex items-center justify-between">
                  <dt className="text-muted-foreground">AI mode</dt>
                  <dd>
                    <Badge tone={system.data.aiMode === 'Mock' ? 'neutral' : 'accent'}>{system.data.aiMode}</Badge>
                  </dd>
                </div>
              </dl>
            )}
          </CardContent>
        </Card>
      </div>
    </div>
  )
}
