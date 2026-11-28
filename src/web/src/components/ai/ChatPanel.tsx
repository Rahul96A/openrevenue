import { useEffect, useRef, useState, type ReactNode } from 'react'
import { AlertTriangle, Check, Loader2, RotateCcw, Send, Sparkles, Wrench, X } from 'lucide-react'
import { useGetSystemInfo } from '@/api/generated/endpoints/system/system'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/primitives'
import type { ChatAttachment, ChatMessageView, useAgentChat } from '@/lib/ai'
import { cn } from '@/lib/utils'

type Chat = ReturnType<typeof useAgentChat>

/** Tool calls the agent made for a reply, shown as small chips (failures included). */
function ToolChips({ tools }: { tools: ChatMessageView['tools'] }) {
  if (tools.length === 0) return null
  return (
    <ul className="mt-2 flex flex-wrap gap-1.5" aria-label="Tools used">
      {tools.map((t, i) => (
        <li
          key={`${t.name}-${i}`}
          title={t.summary ?? undefined}
          className={cn(
            'inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[11px]',
            t.status === 'failed' ? 'border-destructive/40 text-destructive' : 'text-muted-foreground',
          )}
        >
          {t.status === 'started' ? <Loader2 className="size-3 animate-spin" aria-hidden /> : t.status === 'failed' ? <AlertTriangle className="size-3" aria-hidden /> : <Wrench className="size-3" aria-hidden />}
          {t.label}
          {t.status === 'done' && <Check className="size-3 text-success" aria-hidden />}
          <span className="sr-only">{t.status === 'started' ? 'running' : t.status}</span>
        </li>
      ))}
    </ul>
  )
}

/** "AI suggestion — review before …" wrapper for anything the agent proposes. */
export function SuggestionCard({ action, children }: { action: string; children: ReactNode }) {
  return (
    <div className="mt-2 overflow-hidden rounded-lg border border-accent/50 bg-card">
      <p className="flex items-center gap-1.5 border-b border-accent/30 bg-accent/10 px-3 py-1.5 text-[11px] font-medium text-accent-foreground dark:text-accent">
        <Sparkles className="size-3" aria-hidden /> AI suggestion — review before {action}
      </p>
      <div className="p-3">{children}</div>
    </div>
  )
}

export function ChatPanel({
  chat,
  title,
  description,
  suggestions,
  placeholder = 'Ask a question…',
  renderAttachment,
  onClose,
  headerExtra,
  className,
  showMode = true,
}: {
  chat: Chat
  title: string
  description: string
  suggestions: string[]
  placeholder?: string
  renderAttachment: (attachment: ChatAttachment) => ReactNode
  onClose?: () => void
  headerExtra?: ReactNode
  className?: string
  showMode?: boolean
}) {
  const [text, setText] = useState('')
  const scroller = useRef<HTMLDivElement>(null)
  const input = useRef<HTMLTextAreaElement>(null)
  const { data: info } = useGetSystemInfo({ query: { staleTime: 5 * 60_000, enabled: showMode } })
  const isMock = info?.aiMode.toLowerCase() === 'mock'

  useEffect(() => {
    scroller.current?.scrollTo({ top: scroller.current.scrollHeight })
  }, [chat.messages])

  useEffect(() => {
    input.current?.focus()
  }, [])

  const submit = () => {
    if (!text.trim() || chat.busy) return
    void chat.send(text)
    setText('')
  }

  return (
    <section className={cn('flex h-full flex-col bg-card', className)} aria-label={title}>
      <header className="flex items-start justify-between gap-3 border-b px-4 py-3">
        <div className="min-w-0">
          <h2 className="flex items-center gap-2 font-semibold">
            <Sparkles className="size-4 text-accent" aria-hidden /> {title}
            {showMode && info && <Badge tone={isMock ? 'neutral' : 'accent'}>{isMock ? 'Mock mode · $0' : 'Azure OpenAI'}</Badge>}
          </h2>
          <p className="text-xs text-muted-foreground">{description}</p>
          {headerExtra}
        </div>
        <div className="flex shrink-0 gap-1">
          {chat.messages.length > 0 && (
            <Button variant="ghost" size="icon" onClick={chat.reset} aria-label="Start a new conversation" title="New conversation">
              <RotateCcw />
            </Button>
          )}
          {onClose && (
            <Button variant="ghost" size="icon" onClick={onClose} aria-label="Close assistant">
              <X />
            </Button>
          )}
        </div>
      </header>

      <div ref={scroller} className="flex-1 space-y-4 overflow-y-auto px-4 py-4" aria-live="polite" aria-busy={chat.busy}>
        {chat.loadingHistory ? (
          <p className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader2 className="size-4 animate-spin" aria-hidden /> Loading conversation…
          </p>
        ) : chat.messages.length === 0 ? (
          <div className="space-y-2">
            <p className="text-sm text-muted-foreground">Try one of these:</p>
            {suggestions.map((s) => (
              <button key={s} type="button" onClick={() => void chat.send(s)} className="block w-full rounded-lg border px-3 py-2 text-left text-sm hover:bg-muted">
                {s}
              </button>
            ))}
          </div>
        ) : (
          chat.messages.map((m) =>
            m.role === 'user' ? (
              <div key={m.id} className="ml-8 rounded-lg bg-primary px-3 py-2 text-sm text-primary-foreground">
                <span className="sr-only">You: </span>
                {m.content}
              </div>
            ) : (
              <div key={m.id} className="mr-2 text-sm">
                <span className="sr-only">Assistant: </span>
                {m.content && <p className="whitespace-pre-wrap leading-relaxed">{m.content}</p>}
                {m.streaming && !m.content && (
                  <p className="flex items-center gap-2 text-muted-foreground">
                    <Loader2 className="size-4 animate-spin" aria-hidden /> Thinking…
                  </p>
                )}
                <ToolChips tools={m.tools} />
                {m.attachments.map((a, i) => (
                  <div key={i}>{renderAttachment(a)}</div>
                ))}
                {m.error && (
                  <p role="alert" className="mt-2 flex items-start gap-2 rounded-md border border-destructive/30 bg-destructive/5 px-3 py-2 text-xs text-destructive">
                    <AlertTriangle className="mt-0.5 size-3.5 shrink-0" aria-hidden /> {m.error.message}
                  </p>
                )}
              </div>
            ),
          )
        )}
      </div>

      <form
        className="border-t p-3"
        onSubmit={(e) => {
          e.preventDefault()
          submit()
        }}
      >
        <label htmlFor={`chat-${title}`} className="sr-only">
          Message {title}
        </label>
        <div className="flex items-end gap-2">
          <textarea
            id={`chat-${title}`}
            ref={input}
            rows={2}
            maxLength={2000}
            value={text}
            onChange={(e) => setText(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault()
                submit()
              }
            }}
            placeholder={placeholder}
            className="min-h-10 flex-1 resize-none rounded-md border border-input bg-background px-3 py-2 text-sm focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-ring"
          />
          <Button type="submit" size="icon" disabled={!text.trim() || chat.busy} aria-label="Send">
            {chat.busy ? <Loader2 className="animate-spin" /> : <Send />}
          </Button>
        </div>
        <p className="mt-1.5 text-[11px] text-muted-foreground">AI can make mistakes. Proposals are never saved or sent until you confirm.</p>
      </form>
    </section>
  )
}
