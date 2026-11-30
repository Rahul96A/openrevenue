import { useState } from 'react'
import { Mail, RefreshCw } from 'lucide-react'
import { useGetOutboxEmail, useListOutboxEmails } from '@/api/generated/endpoints/outbox/outbox'
import { Button } from '@/components/ui/button'
import { PageHeader } from '@/components/ui/form'
import { Card, CardContent, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { formatDateTime, relativeTime } from '@/lib/format'
import { cn } from '@/lib/utils'

/**
 * Hosted demo mailbox: with Email:Delivery=Outbox the API stores every email instead of sending it, so quote links,
 * invoices, reminders and portal sign-in links can be opened from here.
 */
export function OutboxPage() {
  const list = useListOutboxEmails({ query: { refetchInterval: 15_000 } })
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const emails = list.data?.emails ?? []
  const activeId = selectedId ?? emails[0]?.id ?? null

  return (
    <div className="mx-auto max-w-6xl space-y-5">
      <PageHeader
        title="Outbox"
        description="This demo doesn't send email. Every message the app would send lands here — open one and use its links."
        actions={
          <Button variant="outline" onClick={() => void list.refetch()} loading={list.isFetching && !list.isPending}>
            <RefreshCw aria-hidden /> Refresh
          </Button>
        }
      />
      {list.isError ? (
        <ErrorState message="Could not load the outbox." onRetry={() => void list.refetch()} />
      ) : list.isPending ? (
        <div className="grid gap-4 lg:grid-cols-[22rem_1fr]">
          <Skeleton className="h-96" />
          <Skeleton className="h-96" />
        </div>
      ) : !list.data.enabled ? (
        <EmptyState
          icon={<Mail />}
          title="Emails are delivered by SMTP"
          description="The outbox is only used when the API runs with Email:Delivery=Outbox. Locally, open Mailpit instead."
        />
      ) : emails.length === 0 ? (
        <EmptyState icon={<Mail />} title="No emails yet" description="Send a quote, run billing or request a portal sign-in link — the email shows up here." />
      ) : (
        <div className="grid gap-4 lg:grid-cols-[22rem_1fr]">
          <Card className="overflow-hidden">
            <ul className="max-h-[70vh] divide-y overflow-y-auto" aria-label="Captured emails">
              {emails.map((email) => (
                <li key={email.id}>
                  <button
                    type="button"
                    onClick={() => setSelectedId(email.id)}
                    aria-current={email.id === activeId ? 'true' : undefined}
                    className={cn(
                      'w-full px-4 py-3 text-left transition-colors hover:bg-muted/60 focus-visible:bg-muted focus-visible:outline-none',
                      email.id === activeId && 'bg-muted',
                    )}
                  >
                    <span className="block truncate text-sm font-medium">{email.subject}</span>
                    <span className="mt-0.5 flex justify-between gap-2 text-xs text-muted-foreground">
                      <span className="truncate">To {email.toName ? `${email.toName} <${email.toEmail}>` : email.toEmail}</span>
                      <time dateTime={email.createdAt} title={formatDateTime(email.createdAt)} className="shrink-0">
                        {relativeTime(email.createdAt)}
                      </time>
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          </Card>
          {activeId && <EmailPreview id={activeId} />}
        </div>
      )}
    </div>
  )
}

function EmailPreview({ id }: { id: string }) {
  const email = useGetOutboxEmail(id)
  if (email.isError) return <ErrorState message="Could not load this email." onRetry={() => void email.refetch()} />
  if (email.isPending) return <Skeleton className="h-96" />
  const { subject, toEmail, toName, createdAt, htmlBody } = email.data
  return (
    <Card className="overflow-hidden">
      <div className="space-y-1 border-b px-5 py-4">
        <h2 className="text-base font-semibold">{subject}</h2>
        <p className="text-sm text-muted-foreground">
          To {toName ? `${toName} <${toEmail}>` : toEmail} · {formatDateTime(createdAt)}
        </p>
      </div>
      <CardContent className="p-0">
        {/* Sandboxed: no scripts or same-origin access; links open in a new tab. */}
        <iframe
          title={`Email: ${subject}`}
          sandbox="allow-popups allow-popups-to-escape-sandbox"
          srcDoc={`<base target="_blank">${htmlBody}`}
          className="h-[65vh] w-full bg-white"
        />
      </CardContent>
    </Card>
  )
}
