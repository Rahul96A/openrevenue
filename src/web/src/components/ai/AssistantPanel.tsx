import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { useAgentChat } from '@/lib/ai'
import { useAuth } from '@/lib/auth'
import { ROLES } from '@/lib/roles'
import { cn } from '@/lib/utils'
import { renderAgentAttachment } from './renderAttachment'
import { ChatPanel } from './ChatPanel'

export type StaffAgent = 'quote-copilot' | 'data-qa'

interface AssistantState {
  open: boolean
  agent: StaffAgent
  dealId?: string
  dealName?: string
  show: (agent: StaffAgent, deal?: { id: string; name: string }) => void
  close: () => void
}

const AssistantContext = createContext<AssistantState | null>(null)

// eslint-disable-next-line react-refresh/only-export-components
export function useAssistant() {
  const ctx = useContext(AssistantContext)
  if (!ctx) throw new Error('useAssistant must be used inside AssistantProvider')
  return ctx
}

export function AssistantProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<{ open: boolean; agent: StaffAgent; dealId?: string; dealName?: string }>({ open: false, agent: 'quote-copilot' })
  const show = useCallback((agent: StaffAgent, deal?: { id: string; name: string }) => setState({ open: true, agent, dealId: deal?.id, dealName: deal?.name }), [])
  const close = useCallback(() => setState((s) => ({ ...s, open: false })), [])
  const value = useMemo(() => ({ ...state, show, close }), [state, show, close])
  return <AssistantContext.Provider value={value}>{children}</AssistantContext.Provider>
}

const AGENTS: Record<StaffAgent, { title: string; description: string; suggestions: (deal?: string) => string[] }> = {
  'quote-copilot': {
    title: 'Quote Copilot',
    description: 'Drafts quotes, summarises deals and writes cover emails. You review everything before it is saved or sent.',
    suggestions: (deal) =>
      deal
        ? ['Summarise this deal', '25 Pro seats, 10% discount, add onboarding', 'Write a cover email for the latest quote']
        : ['Create a quote for Acme: 25 Pro seats annual, 20% discount, add onboarding', 'Summarise the Globex deal', 'What products can I quote?'],
  },
  'data-qa': {
    title: 'Data Q&A',
    description: 'Ask about revenue. Answers come from the fixed report functions — never free-form SQL.',
    suggestions: () => ['MRR trend last 6 months', 'What was collected in Q3 by product?', 'Who are our top customers this year?', 'Show the receivables aging'],
  },
}

function AgentChat({ agent, dealId, dealName, onClose }: { agent: StaffAgent; dealId?: string; dealName?: string; onClose: () => void }) {
  const { hasRole } = useAuth()
  const extraBody = useMemo(() => (dealId ? { dealId } : undefined), [dealId])
  const chat = useAgentChat({
    endpoint: `/api/ai/chat/${agent}`,
    // Opened from a deal: start fresh with that deal as context instead of restoring an older conversation.
    latestUrl: dealId ? undefined : `/api/ai/conversations/latest?agent=${agent === 'quote-copilot' ? 'QuoteCopilot' : 'DataQa'}`,
    extraBody,
  })
  const meta = AGENTS[agent]
  return (
    <ChatPanel
      chat={chat}
      title={meta.title}
      description={meta.description}
      suggestions={meta.suggestions(dealName)}
      placeholder={agent === 'data-qa' ? 'e.g. MRR trend last 6 months' : dealName ? `Ask about ${dealName}…` : 'e.g. Quote for Acme: 25 Pro seats, 10% off'}
      headerExtra={dealName && agent === 'quote-copilot' ? <p className="mt-1 text-xs font-medium text-primary">Working on: {dealName}</p> : undefined}
      renderAttachment={(a) => renderAgentAttachment(a, { canSaveQuotes: hasRole(ROLES.Admin, ROLES.SalesRep) })}
      onClose={onClose}
      className="h-full"
    />
  )
}

/** Right-hand assistant panel for staff (non-modal: the page stays usable). */
export function AssistantPanel() {
  const { open, agent, dealId, dealName, show, close } = useAssistant()

  useEffect(() => {
    if (!open) return
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && close()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open, close])

  if (!open) return null
  return (
    <aside className="fixed inset-y-0 right-0 z-40 flex w-full max-w-md flex-col border-l bg-card shadow-2xl" aria-label="AI assistant">
      <div role="tablist" aria-label="Assistant" className="flex gap-1 border-b px-3 pt-2">
        {(Object.keys(AGENTS) as StaffAgent[]).map((key) => (
          <button
            key={key}
            role="tab"
            type="button"
            aria-selected={agent === key}
            onClick={() => show(key, key === 'quote-copilot' && dealId ? { id: dealId, name: dealName ?? '' } : undefined)}
            className={cn('-mb-px border-b-2 px-3 py-2 text-sm font-medium', agent === key ? 'border-primary text-foreground' : 'border-transparent text-muted-foreground hover:text-foreground')}
          >
            {AGENTS[key].title}
          </button>
        ))}
      </div>
      <div className="min-h-0 flex-1">
        <AgentChat key={`${agent}-${dealId ?? ''}`} agent={agent} dealId={agent === 'quote-copilot' ? dealId : undefined} dealName={agent === 'quote-copilot' ? dealName : undefined} onClose={close} />
      </div>
    </aside>
  )
}
