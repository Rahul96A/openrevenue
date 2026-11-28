import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Bot, Copy, Download, FileSpreadsheet, Plus, Send, Trash2, Webhook } from 'lucide-react'
import { toast } from 'sonner'
import {
  createWebhookEndpoint,
  deleteWebhookEndpoint,
  sendTestWebhook,
  updateWebhookEndpoint,
  useGetIntegrationsStatus,
  useListWebhookDeliveries,
  useListWebhookEndpoints,
} from '@/api/generated/endpoints/integrations/integrations'
import type { WebhookEndpointDto } from '@/api/generated/model'
import { apiDownload } from '@/api/http'
import { Button } from '@/components/ui/button'
import { ConfirmDialog, Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, PageHeader } from '@/components/ui/form'
import { Badge, Card, CardContent, CardDescription, CardHeader, CardTitle, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { formatDateTime, relativeTime } from '@/lib/format'
import { ROLES } from '@/lib/roles'

const iso = (d: Date) => d.toLocaleDateString('en-CA')

export function IntegrationsPage() {
  const { hasRole } = useAuth()
  const status = useGetIntegrationsStatus()
  return (
    <div className="mx-auto max-w-5xl space-y-5">
      <PageHeader title="Integrations" description="Connect OpenRevenue to your ledger, your own systems and external AI assistants." />
      {status.isError ? (
        <ErrorState message="Could not load integrations." onRetry={() => void status.refetch()} />
      ) : status.isPending ? (
        <Skeleton className="h-60 w-full" />
      ) : (
        <>
          {hasRole(ROLES.Admin, ROLES.Finance) && <AccountingCard providers={status.data.accounting} />}
          {hasRole(ROLES.Admin) && <WebhooksCard events={status.data.webhookEvents} />}
          {status.data.mcpEnabled && <McpCard path={status.data.mcpPath} />}
        </>
      )}
    </div>
  )
}

function AccountingCard({ providers }: { providers: { provider: string; name: string; configured: boolean }[] }) {
  // Default: last full calendar month (computed once on mount).
  const [from, setFrom] = useState(() => {
    const today = new Date()
    return iso(new Date(today.getFullYear(), today.getMonth() - 1, 1))
  })
  const [to, setTo] = useState(() => {
    const today = new Date()
    return iso(new Date(today.getFullYear(), today.getMonth(), 0))
  })
  const [busy, setBusy] = useState(false)
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <FileSpreadsheet className="size-4 text-primary" aria-hidden /> Accounting
        </CardTitle>
        <CardDescription>A double-entry journal of invoices, payments and credit notes. The CSV imports into QuickBooks, Xero and most ledgers.</CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="flex flex-col gap-3 sm:flex-row sm:items-end">
          <Field label="From" htmlFor="acc-from" className="sm:w-44">
            <Input id="acc-from" type="date" value={from} max={to} onChange={(e) => e.target.value && setFrom(e.target.value)} />
          </Field>
          <Field label="To" htmlFor="acc-to" className="sm:w-44">
            <Input id="acc-to" type="date" value={to} min={from} onChange={(e) => e.target.value && setTo(e.target.value)} />
          </Field>
          <Button
            loading={busy}
            onClick={async () => {
              setBusy(true)
              try {
                await apiDownload(`/api/integrations/accounting/csv/export?from=${from}&to=${to}`, `openrevenue-journal-${from}-${to}.csv`)
              } catch (error) {
                toast.error(problemMessage(error))
              } finally {
                setBusy(false)
              }
            }}
          >
            <Download aria-hidden /> Download CSV journal
          </Button>
        </div>
        <ul className="flex flex-wrap gap-2" aria-label="Accounting connectors">
          {providers.map((p) => (
            <li key={p.provider}>
              <Badge tone={p.configured ? 'success' : 'neutral'}>
                {p.name}: {p.configured ? 'available' : 'connector coming soon'}
              </Badge>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  )
}

function WebhooksCard({ events }: { events: string[] }) {
  const queryClient = useQueryClient()
  const endpoints = useListWebhookEndpoints()
  const deliveries = useListWebhookDeliveries(undefined, { query: { refetchInterval: 15_000 } })
  const [adding, setAdding] = useState(false)
  const [secret, setSecret] = useState<string | null>(null)
  const [deleting, setDeleting] = useState<WebhookEndpointDto | null>(null)
  const refresh = () => invalidateApi(queryClient, '/api/integrations')

  return (
    <Card>
      <CardHeader className="flex-row items-start justify-between gap-3">
        <div>
          <CardTitle className="flex items-center gap-2">
            <Webhook className="size-4 text-primary" aria-hidden /> Webhooks
          </CardTitle>
          <CardDescription>
            Signed HTTPS notifications for quote and billing events. Verify <code className="text-xs">OpenRevenue-Signature</code>: HMAC-SHA256 of <code className="text-xs">timestamp.body</code> with your secret.
          </CardDescription>
        </div>
        <Button size="sm" onClick={() => setAdding(true)}>
          <Plus aria-hidden /> Add endpoint
        </Button>
      </CardHeader>
      <CardContent className="space-y-4">
        {endpoints.isPending ? (
          <Skeleton className="h-16 w-full" />
        ) : endpoints.isError ? (
          <ErrorState message="Could not load endpoints." onRetry={() => void endpoints.refetch()} />
        ) : endpoints.data.length === 0 ? (
          <EmptyState icon={<Webhook />} title="No endpoints yet" description="Add an HTTPS URL to receive events such as invoice.paid." />
        ) : (
          <ul className="divide-y rounded-lg border">
            {endpoints.data.map((e) => (
              <li key={e.id} className="flex flex-wrap items-center justify-between gap-3 px-3 py-2.5 text-sm">
                <div className="min-w-0">
                  <p className="truncate font-medium">{e.url}</p>
                  <p className="text-xs text-muted-foreground">
                    {e.events.join(', ')}
                    {e.lastDeliveryAt && ` · last delivery ${relativeTime(e.lastDeliveryAt)} (${e.lastStatusCode ?? 'no response'})`}
                  </p>
                </div>
                <div className="flex items-center gap-1">
                  <label className="mr-2 flex items-center gap-1.5 text-xs">
                    <input
                      type="checkbox"
                      checked={e.isActive}
                      onChange={async (ev) => {
                        try {
                          await updateWebhookEndpoint(e.id, { url: e.url, description: e.description, events: e.events, isActive: ev.target.checked })
                          await refresh()
                        } catch (error) {
                          toast.error(problemMessage(error))
                        }
                      }}
                    />
                    Active
                  </label>
                  <Button
                    variant="outline"
                    size="sm"
                    onClick={async () => {
                      try {
                        const d = await sendTestWebhook(e.id)
                        await refresh()
                        if (d.status === 'Succeeded') toast.success(`Test event delivered (${d.responseCode})`)
                        else toast.error(`Test failed: ${d.error ?? d.responseCode}`)
                      } catch (error) {
                        toast.error(problemMessage(error))
                      }
                    }}
                  >
                    <Send aria-hidden /> Test
                  </Button>
                  <Button variant="ghost" size="icon" aria-label={`Delete ${e.url}`} onClick={() => setDeleting(e)}>
                    <Trash2 />
                  </Button>
                </div>
              </li>
            ))}
          </ul>
        )}

        {deliveries.data && deliveries.data.length > 0 && (
          <div>
            <p className="mb-1 text-xs font-medium uppercase tracking-wide text-muted-foreground">Recent deliveries</p>
            <ul className="space-y-1 text-xs">
              {deliveries.data.slice(0, 8).map((d) => (
                <li key={d.id} className="flex flex-wrap items-center gap-2">
                  <Badge tone={d.status === 'Succeeded' ? 'success' : d.status === 'Failed' ? 'danger' : 'warning'}>{d.status}</Badge>
                  <code>{d.eventType}</code>
                  <span className="text-muted-foreground">
                    {formatDateTime(d.createdAt)} · {d.attempts} attempt{d.attempts === 1 ? '' : 's'}
                    {d.error ? ` · ${d.error}` : ''}
                  </span>
                </li>
              ))}
            </ul>
          </div>
        )}
      </CardContent>

      <Dialog open={adding} onOpenChange={setAdding}>
        {adding && (
          <DialogContent title="Add webhook endpoint">
            <EndpointForm
              events={events}
              onDone={() => setAdding(false)}
              onSave={async (input) => {
                const created = await createWebhookEndpoint(input)
                await refresh()
                setSecret(created.secret)
              }}
            />
          </DialogContent>
        )}
      </Dialog>
      <Dialog open={secret !== null} onOpenChange={(open) => !open && setSecret(null)}>
        {secret && (
          <DialogContent title="Signing secret" description="Copy it now — it won't be shown again. Store it in your receiver's configuration.">
            <code className="block break-all rounded bg-muted px-3 py-2 text-sm">{secret}</code>
            <DialogFooter>
              <Button
                variant="outline"
                onClick={() => {
                  void navigator.clipboard?.writeText(secret)
                  toast.success('Secret copied')
                }}
              >
                <Copy aria-hidden /> Copy
              </Button>
              <Button onClick={() => setSecret(null)}>Done</Button>
            </DialogFooter>
          </DialogContent>
        )}
      </Dialog>
      <ConfirmDialog
        open={deleting !== null}
        onOpenChange={(open) => !open && setDeleting(null)}
        title="Delete this endpoint?"
        description={`${deleting?.url ?? ''} stops receiving events and its delivery history is removed.`}
        onConfirm={async () => {
          if (!deleting) return
          try {
            await deleteWebhookEndpoint(deleting.id)
            await refresh()
            setDeleting(null)
          } catch (error) {
            toast.error(problemMessage(error))
          }
        }}
      />
    </Card>
  )
}

function EndpointForm({ events, onDone, onSave }: { events: string[]; onDone: () => void; onSave: (input: { url: string; description: string | null; events: string[]; isActive: boolean }) => Promise<void> }) {
  const [url, setUrl] = useState('https://')
  const [description, setDescription] = useState('')
  const [selected, setSelected] = useState<string[]>(events)
  const [saving, setSaving] = useState(false)
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave({ url: url.trim(), description: description.trim() || null, events: selected, isActive: true })
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <Field label="Endpoint URL" htmlFor="wh-url" hint="HTTPS only. Private and local network addresses are blocked.">
        <Input id="wh-url" type="url" value={url} onChange={(e) => setUrl(e.target.value)} autoFocus />
      </Field>
      <Field label="Description (optional)" htmlFor="wh-desc">
        <Input id="wh-desc" maxLength={200} value={description} onChange={(e) => setDescription(e.target.value)} />
      </Field>
      <fieldset className="space-y-1.5">
        <legend className="text-sm font-medium">Events</legend>
        {events.map((ev) => (
          <label key={ev} className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={selected.includes(ev)} onChange={(e) => setSelected((s) => (e.target.checked ? [...s, ev] : s.filter((x) => x !== ev)))} />
            <code>{ev}</code>
          </label>
        ))}
      </fieldset>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" disabled={!/^https?:\/\/.+/.test(url) || selected.length === 0} loading={saving}>
          Add endpoint
        </Button>
      </DialogFooter>
    </form>
  )
}

function McpCard({ path }: { path: string }) {
  const url = `${window.location.origin}${path}`
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <Bot className="size-4 text-primary" aria-hidden /> AI assistants (MCP)
        </CardTitle>
        <CardDescription>
          External AI clients can query OpenRevenue read-only over the Model Context Protocol: search deals, invoice status and the receivables summary. Calls use your sign-in token, respect your role and are logged.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-2 text-sm">
        <p>
          Server URL: <code className="rounded bg-muted px-1.5 py-0.5">{url}</code> (Streamable HTTP)
        </p>
        <p className="text-muted-foreground">
          Authenticate with an <code className="text-xs">Authorization: Bearer &lt;token&gt;</code> header from <code className="text-xs">POST /api/auth/login</code>. See the README for a client configuration example.
        </p>
      </CardContent>
    </Card>
  )
}
