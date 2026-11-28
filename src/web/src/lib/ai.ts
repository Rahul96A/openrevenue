import { useCallback, useEffect, useRef, useState } from 'react'
import { apiBaseUrl, apiFetch, getAccessToken } from '@/api/http'
import type { AiConversationDto } from '@/api/generated/model'

export type ToolStatus = 'started' | 'done' | 'failed'

export interface ChatTool {
  name: string
  label: string
  status: ToolStatus
  summary?: string | null
}

export interface ChatAttachment {
  kind: string
  // Shape depends on kind (quoteProposal, emailDraft, report, paymentProposal, …); renderers narrow it.
  payload: Record<string, unknown>
}

export interface ChatMessageView {
  id: string
  role: 'user' | 'assistant'
  content: string
  tools: ChatTool[]
  attachments: ChatAttachment[]
  error?: { message: string; code: string }
  streaming?: boolean
}

interface AgentChatOptions {
  /** POST endpoint that streams server-sent events. */
  endpoint: string
  /** GET endpoint returning the latest conversation (204 when none). */
  latestUrl?: string
  /** Extra fields sent with every message (e.g. the open deal). */
  extraBody?: Record<string, unknown>
  /** Send the bearer token (off for the anonymous quote-link chat). */
  authenticated?: boolean
}

const uid = () => Math.random().toString(36).slice(2)

/** Parses an SSE stream into (event, data) pairs. */
async function* readEvents(response: Response): AsyncGenerator<{ event: string; data: unknown }> {
  const reader = response.body!.getReader()
  const decoder = new TextDecoder()
  let buffer = ''
  for (;;) {
    const { value, done } = await reader.read()
    if (done) break
    buffer += decoder.decode(value, { stream: true })
    let boundary: number
    while ((boundary = buffer.indexOf('\n\n')) >= 0) {
      const block = buffer.slice(0, boundary)
      buffer = buffer.slice(boundary + 2)
      let event = 'message'
      let data = ''
      for (const line of block.split('\n')) {
        if (line.startsWith('event: ')) event = line.slice(7)
        else if (line.startsWith('data: ')) data += line.slice(6)
      }
      if (data) yield { event, data: JSON.parse(data) }
    }
  }
}

/**
 * Streaming chat with an OpenRevenue agent: sends a message, renders text deltas as they arrive, tracks tool calls
 * and structured attachments, and restores the latest conversation on mount.
 */
export function useAgentChat({ endpoint, latestUrl, extraBody, authenticated = true }: AgentChatOptions) {
  const [messages, setMessages] = useState<ChatMessageView[]>([])
  const [busy, setBusy] = useState(false)
  const [loadingHistory, setLoadingHistory] = useState(Boolean(latestUrl))
  const conversationId = useRef<string | null>(null)
  const abort = useRef<AbortController | null>(null)

  useEffect(() => {
    if (!latestUrl) return
    let cancelled = false
    apiFetch<AiConversationDto | undefined>(latestUrl)
      .then((c) => {
        if (cancelled || !c) return
        conversationId.current = c.id
        setMessages(
          c.messages.map((m) => ({
            id: m.id,
            role: m.role === 'user' ? 'user' : 'assistant',
            content: m.content,
            tools: m.tools.map((t) => ({ name: t.name, label: t.label, status: t.status as ToolStatus, summary: t.summary })),
            attachments: m.attachments as ChatAttachment[],
          })),
        )
      })
      .catch(() => undefined)
      .finally(() => !cancelled && setLoadingHistory(false))
    return () => {
      cancelled = true
    }
  }, [latestUrl])

  useEffect(() => () => abort.current?.abort(), [])

  const update = (id: string, change: (m: ChatMessageView) => ChatMessageView) => setMessages((all) => all.map((m) => (m.id === id ? change(m) : m)))

  const send = useCallback(
    async (text: string) => {
      const message = text.trim()
      if (!message || busy) return
      const replyId = uid()
      setMessages((all) => [
        ...all,
        { id: uid(), role: 'user', content: message, tools: [], attachments: [] },
        { id: replyId, role: 'assistant', content: '', tools: [], attachments: [], streaming: true },
      ])
      setBusy(true)
      abort.current = new AbortController()
      try {
        const headers: Record<string, string> = { 'Content-Type': 'application/json', Accept: 'text/event-stream' }
        const token = getAccessToken()
        if (authenticated && token) headers.Authorization = `Bearer ${token}`
        const response = await fetch(`${apiBaseUrl}${endpoint}`, {
          method: 'POST',
          headers,
          body: JSON.stringify({ message, conversationId: conversationId.current, ...extraBody }),
          signal: abort.current.signal,
        })
        if (!response.ok || !response.body) {
          let detail = response.status === 429 ? 'Too many requests — wait a moment and try again.' : 'The assistant is unavailable right now.'
          try {
            const problem = (await response.json()) as { detail?: string; title?: string }
            detail = problem.detail ?? problem.title ?? detail
          } catch {
            // keep the default message
          }
          update(replyId, (m) => ({ ...m, streaming: false, error: { message: detail, code: String(response.status) } }))
          return
        }

        for await (const { event, data } of readEvents(response)) {
          const d = data as Record<string, unknown>
          if (event === 'conversation') conversationId.current = String(d.id)
          else if (event === 'delta') update(replyId, (m) => ({ ...m, content: m.content + String(d.text) }))
          else if (event === 'tool')
            update(replyId, (m) => {
              const tool = d as unknown as ChatTool
              const rest = m.tools.filter((t) => !(t.name === tool.name && t.status === 'started'))
              return { ...m, tools: [...rest, tool] }
            })
          else if (event === 'attachment') update(replyId, (m) => ({ ...m, attachments: [...m.attachments, d as unknown as ChatAttachment] }))
          else if (event === 'error') update(replyId, (m) => ({ ...m, error: { message: String(d.message), code: String(d.code) } }))
          else if (event === 'done') update(replyId, (m) => ({ ...m, id: String(d.messageId), streaming: false }))
        }
      } catch (error) {
        if ((error as Error).name !== 'AbortError') {
          update(replyId, (m) => ({ ...m, error: { message: 'The connection was interrupted. Please try again.', code: 'network' } }))
        }
      } finally {
        setMessages((all) => all.map((m) => (m.streaming ? { ...m, streaming: false } : m)))
        setBusy(false)
      }
    },
    [busy, endpoint, extraBody, authenticated],
  )

  const reset = useCallback(() => {
    abort.current?.abort()
    conversationId.current = null
    setMessages([])
  }, [])

  return { messages, send, busy, reset, loadingHistory }
}
