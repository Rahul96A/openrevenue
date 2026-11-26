import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import { createActivity, deleteActivity, setTaskCompletion, useGetTimeline } from '@/api/generated/endpoints/activities/activities'
import type { ActivityDto, ActivityKind } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Field, Textarea } from '@/components/ui/form'
import { Card, CardContent, CardHeader, CardTitle, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { ACTIVITY_META, DueIcon, LOGGABLE_KINDS } from '@/lib/crm'
import { formatDateTime, relativeTime, toDateTimeLocal } from '@/lib/format'
import { ROLES } from '@/lib/roles'
import { cn } from '@/lib/utils'
import { OwnerSelect } from './pickers'

export interface TimelineTarget {
  companyId?: string
  contactId?: string
  dealId?: string
}

/** Invalidate everything a timeline change can affect (timelines, task lists, home KPIs, search). */
const invalidateActivities = (queryClient: ReturnType<typeof useQueryClient>) =>
  invalidateApi(queryClient, '/api/activities', '/api/tasks', '/api/crm', '/api/search')

export function ActivityTimeline({ target, className }: { target: TimelineTarget; className?: string }) {
  const timeline = useGetTimeline({ ...target, take: 100 })

  return (
    <Card className={className}>
      <CardHeader>
        <CardTitle>Activity</CardTitle>
      </CardHeader>
      <CardContent className="space-y-5">
        <ActivityComposer target={target} />
        {timeline.isPending ? (
          <div className="space-y-3" aria-label="Loading activity">
            {[0, 1, 2].map((i) => (
              <Skeleton key={i} className="h-16 w-full" />
            ))}
          </div>
        ) : timeline.isError ? (
          <ErrorState message="Could not load the timeline." onRetry={() => void timeline.refetch()} />
        ) : timeline.data.length === 0 ? (
          <EmptyState title="No activity yet" description="Log a note, call or task to start the timeline." />
        ) : (
          <ol className="relative space-y-4 before:absolute before:left-4 before:top-2 before:h-[calc(100%-1rem)] before:w-px before:bg-border">
            {timeline.data.map((activity) => (
              <TimelineItem key={activity.id} activity={activity} target={target} />
            ))}
          </ol>
        )}
      </CardContent>
    </Card>
  )
}

function ActivityComposer({ target }: { target: TimelineTarget }) {
  const queryClient = useQueryClient()
  const [kind, setKind] = useState<ActivityKind>('Note')
  const [subject, setSubject] = useState('')
  const [body, setBody] = useState('')
  const [dueAt, setDueAt] = useState(() => toDateTimeLocal(new Date(Date.now() + 2 * 24 * 3600 * 1000)))
  const [assigneeId, setAssigneeId] = useState('')
  const [saving, setSaving] = useState(false)

  const isTask = kind === 'Task'
  const isNote = kind === 'Note'
  // Notes don't need a subject; derive one from the first line.
  const effectiveSubject = isNote ? subject.trim() || body.trim().split('\n')[0]?.slice(0, 120) || '' : subject.trim()
  const canSave = effectiveSubject.length > 0 && !saving

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    if (!canSave) return
    setSaving(true)
    try {
      await createActivity({
        kind,
        subject: effectiveSubject,
        body: body.trim() || null,
        companyId: target.companyId ?? null,
        contactId: target.contactId ?? null,
        dealId: target.dealId ?? null,
        occurredAt: null,
        assigneeId: isTask && assigneeId ? assigneeId : null,
        dueAt: isTask && dueAt ? new Date(dueAt).toISOString() : null,
      })
      setSubject('')
      setBody('')
      await invalidateActivities(queryClient)
      toast.success(`${ACTIVITY_META[kind].label} logged`)
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setSaving(false)
    }
  }

  return (
    <form onSubmit={submit} className="space-y-3 rounded-lg border bg-muted/40 p-3">
      <div role="radiogroup" aria-label="Activity type" className="flex flex-wrap gap-1">
        {LOGGABLE_KINDS.map((k) => {
          const Icon = ACTIVITY_META[k].icon
          return (
            <button
              key={k}
              type="button"
              role="radio"
              aria-checked={kind === k}
              onClick={() => setKind(k)}
              className={cn(
                'inline-flex items-center gap-1.5 rounded-md px-2.5 py-1 text-xs font-medium transition-colors',
                kind === k ? 'bg-card shadow-sm ring-1 ring-border' : 'text-muted-foreground hover:bg-card/60',
              )}
            >
              <Icon className="size-3.5" aria-hidden /> {ACTIVITY_META[k].label}
            </button>
          )
        })}
      </div>
      {!isNote && (
        <Input
          aria-label={isTask ? 'Task title' : 'Subject'}
          placeholder={isTask ? 'What needs to happen?' : 'Subject'}
          value={subject}
          onChange={(e) => setSubject(e.target.value)}
          maxLength={300}
        />
      )}
      <Textarea
        aria-label={isNote ? 'Note' : 'Details'}
        placeholder={isNote ? 'Write a note…' : 'Details (optional)'}
        value={body}
        onChange={(e) => setBody(e.target.value)}
        rows={isNote ? 3 : 2}
        maxLength={8000}
      />
      {isTask && (
        <div className="grid gap-3 sm:grid-cols-2">
          <Field label="Due" htmlFor="task-due">
            <Input id="task-due" type="datetime-local" value={dueAt} onChange={(e) => setDueAt(e.target.value)} />
          </Field>
          <Field label="Assignee" htmlFor="task-assignee">
            <OwnerSelect id="task-assignee" placeholder="Me" value={assigneeId} onChange={(e) => setAssigneeId(e.target.value)} />
          </Field>
        </div>
      )}
      <div className="flex justify-end">
        <Button type="submit" size="sm" disabled={!canSave} loading={saving}>
          {isTask ? 'Create task' : `Log ${ACTIVITY_META[kind].label.toLowerCase()}`}
        </Button>
      </div>
    </form>
  )
}

function TimelineItem({ activity, target }: { activity: ActivityDto; target: TimelineTarget }) {
  const meta = ACTIVITY_META[activity.kind]
  const Icon = meta.icon
  const { user, hasRole } = useAuth()
  const queryClient = useQueryClient()
  const canDelete = LOGGABLE_KINDS.includes(activity.kind) && (activity.actorName === user?.displayName || hasRole(ROLES.Admin))
  const isTask = activity.kind === 'Task'
  // Quick notes derive their subject from the first line; don't print the text twice.
  const title = activity.kind === 'Note' && activity.body?.startsWith(activity.subject) ? 'Note' : activity.subject

  const remove = async () => {
    try {
      await deleteActivity(activity.id)
      await invalidateActivities(queryClient)
      toast.success('Entry deleted')
    } catch (error) {
      toast.error(problemMessage(error))
    }
  }

  return (
    <li className="relative flex gap-3 pl-0">
      <span className={cn('z-10 grid size-8 shrink-0 place-items-center rounded-full ring-4 ring-card', meta.tone)} aria-hidden>
        <Icon className="size-4" />
      </span>
      <div className="min-w-0 flex-1 rounded-lg border bg-card p-3">
        <div className="flex items-start justify-between gap-2">
          <div className="min-w-0">
            {isTask ? (
              <TaskCheckbox task={activity} />
            ) : (
              <p className="text-sm font-medium">{title}</p>
            )}
            <p className="mt-0.5 text-xs text-muted-foreground">
              <span className="sr-only">{meta.label} · </span>
              {activity.actorName} · <time dateTime={activity.occurredAt} title={formatDateTime(activity.occurredAt)}>{relativeTime(activity.occurredAt)}</time>
              {activity.dealName && !target.dealId && (
                <>
                  {' · '}
                  <Link to="/deals/$dealId" params={{ dealId: activity.dealId! }} className="text-primary hover:underline">
                    {activity.dealName}
                  </Link>
                </>
              )}
            </p>
          </div>
          {canDelete && (
            <button type="button" onClick={() => void remove()} className="rounded p-1 text-muted-foreground hover:bg-muted hover:text-destructive" aria-label={`Delete ${meta.label.toLowerCase()}`}>
              <Trash2 className="size-3.5" />
            </button>
          )}
        </div>
        {activity.body && <p className="mt-2 whitespace-pre-line text-sm text-foreground/90">{activity.body}</p>}
      </div>
    </li>
  )
}

/** Checkbox + title for a task; used on timelines and the home page. */
export function TaskCheckbox({ task, showContext = false }: { task: ActivityDto; showContext?: boolean }) {
  const queryClient = useQueryClient()
  const [pending, setPending] = useState(false)
  const done = task.completedAt !== null

  const toggle = async () => {
    setPending(true)
    try {
      await setTaskCompletion(task.id, { completed: !done })
      await invalidateActivities(queryClient)
      if (!done) toast.success('Task completed')
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setPending(false)
    }
  }

  return (
    <div className="flex items-start gap-2.5">
      <input
        type="checkbox"
        checked={done}
        disabled={pending}
        onChange={() => void toggle()}
        aria-label={`Mark "${task.subject}" as ${done ? 'not done' : 'done'}`}
        className="mt-0.5 size-4 shrink-0 cursor-pointer accent-[var(--primary)]"
      />
      <div className="min-w-0">
        <p className={cn('text-sm font-medium', done && 'text-muted-foreground line-through')}>{task.subject}</p>
        <p className="mt-0.5 flex flex-wrap items-center gap-x-2 text-xs text-muted-foreground">
          {task.dueAt && (
            <span className={cn('inline-flex items-center gap-1', task.isOverdue && 'font-medium text-destructive')}>
              <DueIcon className="size-3" aria-hidden />
              {task.isOverdue ? 'Overdue · ' : 'Due '}
              {relativeTime(task.dueAt)}
            </span>
          )}
          {task.assigneeName && <span>→ {task.assigneeName}</span>}
          {showContext && (task.dealName || task.companyName) && (
            task.dealId ? (
              <Link to="/deals/$dealId" params={{ dealId: task.dealId }} className="text-primary hover:underline">
                {task.dealName}
              </Link>
            ) : task.companyId ? (
              <Link to="/companies/$companyId" params={{ companyId: task.companyId }} className="text-primary hover:underline">
                {task.companyName}
              </Link>
            ) : null
          )}
        </p>
      </div>
    </div>
  )
}
