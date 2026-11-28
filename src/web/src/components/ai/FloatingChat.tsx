import { useEffect, useState } from 'react'
import { MessageCircle } from 'lucide-react'
import { useAgentChat } from '@/lib/ai'
import { cn } from '@/lib/utils'
import { renderAgentAttachment } from './renderAttachment'
import { ChatPanel } from './ChatPanel'

interface FloatingChatProps {
  label: string
  title: string
  description: string
  endpoint: string
  latestUrl?: string
  authenticated?: boolean
  suggestions: string[]
  accentColor?: string
}

function Panel({ onClose, ...props }: FloatingChatProps & { onClose: () => void }) {
  const chat = useAgentChat({ endpoint: props.endpoint, latestUrl: props.latestUrl, authenticated: props.authenticated })
  return (
    <ChatPanel
      chat={chat}
      title={props.title}
      description={props.description}
      suggestions={props.suggestions}
      renderAttachment={(a) => renderAgentAttachment(a)}
      onClose={onClose}
      showMode={false}
    />
  )
}

/** Customer-facing chat launcher (portal Billing Agent, quote-page Closing Agent). */
export function FloatingChat(props: FloatingChatProps) {
  const [open, setOpen] = useState(false)

  useEffect(() => {
    if (!open) return
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && setOpen(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open])

  return (
    <>
      {open && (
        <div className="fixed inset-x-2 bottom-20 top-16 z-40 overflow-hidden rounded-xl border shadow-2xl sm:inset-x-auto sm:right-4 sm:top-auto sm:h-[min(640px,calc(100dvh-7rem))] sm:w-[400px]" role="dialog" aria-label={props.title}>
          <Panel {...props} onClose={() => setOpen(false)} />
        </div>
      )}
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        aria-expanded={open}
        className={cn('fixed bottom-4 right-4 z-40 flex items-center gap-2 rounded-full px-4 py-3 text-sm font-medium text-white shadow-lg transition-transform hover:scale-[1.02] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring')}
        style={{ backgroundColor: props.accentColor ?? 'var(--primary)' }}
      >
        <MessageCircle className="size-4" aria-hidden /> {open ? 'Close' : props.label}
      </button>
    </>
  )
}
