import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { useNavigate } from '@tanstack/react-router'
import { Building2, Handshake, Loader2, MessageSquareText, Search, Sparkles, User } from 'lucide-react'
import { useGlobalSearch, useSemanticNoteSearch } from '@/api/generated/endpoints/search/search'
import type { SearchHit, SearchResultType } from '@/api/generated/model'
import { useDebounced } from '@/lib/hooks'
import { cn } from '@/lib/utils'

const TYPE_META: Record<SearchResultType, { label: string; icon: typeof Search }> = {
  Company: { label: 'Companies', icon: Building2 },
  Contact: { label: 'Contacts', icon: User },
  Deal: { label: 'Deals', icon: Handshake },
  Note: { label: 'Notes & activity', icon: MessageSquareText },
}
const ORDER: SearchResultType[] = ['Company', 'Contact', 'Deal', 'Note']

/** Header search (Postgres full-text). Press "/" to focus; arrows + Enter to open a result. */
export function GlobalSearch() {
  const navigate = useNavigate()
  const inputRef = useRef<HTMLInputElement>(null)
  const listId = useId()
  const [query, setQuery] = useState('')
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState(0)
  const debounced = useDebounced(query.trim(), 200)

  const search = useGlobalSearch({ q: debounced, limit: 5 }, { query: { enabled: debounced.length >= 2, staleTime: 15_000 } })
  // Longer, question-like queries also search notes by meaning (pgvector embeddings).
  const semanticEnabled = debounced.split(/\s+/).filter(Boolean).length >= 3
  const semantic = useSemanticNoteSearch({ q: debounced }, { query: { enabled: semanticEnabled, staleTime: 60_000, retry: false } })
  const textHits = useMemo(() => ORDER.flatMap((type) => (search.data ?? []).filter((h) => h.type === type)), [search.data])
  const semanticHits = useMemo<SearchHit[]>(
    () =>
      semanticEnabled
        ? (semantic.data ?? [])
            .filter((n) => !textHits.some((h) => h.id === n.activityId))
            .slice(0, 4)
            .map((n) => ({
              type: 'Note' as SearchResultType,
              id: `ai-${n.activityId}`,
              title: n.title,
              subtitle: [n.dealName ?? n.companyName, n.snippet].filter(Boolean).join(' · '),
              targetType: (n.dealId ? 'Deal' : 'Company') as SearchResultType,
              targetId: n.dealId ?? n.companyId ?? '',
              rank: n.similarity,
            }))
            .filter((h) => h.targetId)
        : [],
    [semantic.data, semanticEnabled, textHits],
  )
  const hits = useMemo(() => [...textHits, ...semanticHits], [textHits, semanticHits])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement
      const typing = ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName) || target.isContentEditable
      if ((e.key === '/' && !typing) || (e.key.toLowerCase() === 'k' && (e.ctrlKey || e.metaKey))) {
        e.preventDefault()
        inputRef.current?.focus()
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])

  const openHit = (hit: SearchHit) => {
    setOpen(false)
    setQuery('')
    inputRef.current?.blur()
    if (hit.targetType === 'Company') void navigate({ to: '/companies/$companyId', params: { companyId: hit.targetId } })
    else if (hit.targetType === 'Contact') void navigate({ to: '/contacts/$contactId', params: { contactId: hit.targetId } })
    else void navigate({ to: '/deals/$dealId', params: { dealId: hit.targetId } })
  }

  const onKeyDown = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown') {
      e.preventDefault()
      setOpen(true)
      setActive((i) => Math.min(i + 1, hits.length - 1))
    } else if (e.key === 'ArrowUp') {
      e.preventDefault()
      setActive((i) => Math.max(i - 1, 0))
    } else if (e.key === 'Enter' && hits[active]) {
      e.preventDefault()
      openHit(hits[active])
    } else if (e.key === 'Escape') {
      setOpen(false)
      inputRef.current?.blur()
    }
  }

  const showPanel = open && debounced.length >= 2

  return (
    <div className="relative w-full max-w-md">
      <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
      <input
        ref={inputRef}
        type="search"
        role="combobox"
        aria-expanded={showPanel}
        aria-controls={listId}
        aria-activedescendant={showPanel && hits[active] ? `${listId}-${active}` : undefined}
        aria-autocomplete="list"
        aria-label="Search companies, contacts, deals and notes"
        placeholder="Search…"
        value={query}
        onChange={(e) => {
          setQuery(e.target.value)
          setActive(0)
          setOpen(true)
        }}
        onFocus={() => setOpen(true)}
        onBlur={() => window.setTimeout(() => setOpen(false), 150)}
        onKeyDown={onKeyDown}
        className="h-9 w-full rounded-md border border-input bg-card pl-9 pr-12 text-sm placeholder:text-muted-foreground focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-ring"
      />
      <kbd className="pointer-events-none absolute right-2.5 top-1/2 hidden -translate-y-1/2 rounded border bg-muted px-1.5 text-[10px] text-muted-foreground sm:block">
        /
      </kbd>

      {showPanel && (
        <div className="absolute left-0 right-0 top-11 z-50 max-h-[70dvh] overflow-y-auto rounded-lg border bg-card p-1 shadow-lg">
          {search.isFetching && hits.length === 0 ? (
            <p className="flex items-center gap-2 p-3 text-sm text-muted-foreground">
              <Loader2 className="size-4 animate-spin" aria-hidden /> Searching…
            </p>
          ) : search.isError ? (
            <p className="p-3 text-sm text-destructive">Search is unavailable right now.</p>
          ) : hits.length === 0 ? (
            <p className="p-3 text-sm text-muted-foreground">{semantic.isFetching ? 'Searching notes by meaning…' : `No matches for “${debounced}”.`}</p>
          ) : (
            <ul id={listId} role="listbox" aria-label="Search results">
              {ORDER.map((type) => {
                const group = textHits.filter((h) => h.type === type)
                if (group.length === 0) return null
                const Icon = TYPE_META[type].icon
                return (
                  <li key={type} role="presentation">
                    <p className="px-2 pb-1 pt-2 text-[11px] font-semibold uppercase tracking-wide text-muted-foreground">{TYPE_META[type].label}</p>
                    <ul role="presentation">
                      {group.map((hit) => {
                        const index = hits.indexOf(hit)
                        return (
                          <li
                            key={`${hit.type}-${hit.id}`}
                            id={`${listId}-${index}`}
                            role="option"
                            aria-selected={index === active}
                            onMouseDown={(e) => e.preventDefault()}
                            onClick={() => openHit(hit)}
                            onMouseEnter={() => setActive(index)}
                            className={cn('flex cursor-pointer items-center gap-2.5 rounded-md px-2 py-1.5 text-sm', index === active && 'bg-muted')}
                          >
                            <Icon className="size-4 shrink-0 text-muted-foreground" aria-hidden />
                            <span className="min-w-0">
                              <span className="block truncate font-medium">{hit.title}</span>
                              {hit.subtitle && <span className="block truncate text-xs text-muted-foreground">{hit.subtitle}</span>}
                            </span>
                          </li>
                        )
                      })}
                    </ul>
                  </li>
                )
              })}
              {semanticHits.length > 0 && (
                <li role="presentation">
                  <p className="flex items-center gap-1 px-2 pb-1 pt-2 text-[11px] font-semibold uppercase tracking-wide text-muted-foreground">
                    <Sparkles className="size-3 text-accent" aria-hidden /> Similar notes · AI
                  </p>
                  <ul role="presentation">
                    {semanticHits.map((hit) => {
                      const index = hits.indexOf(hit)
                      return (
                        <li
                          key={hit.id}
                          id={`${listId}-${index}`}
                          role="option"
                          aria-selected={index === active}
                          onMouseDown={(e) => e.preventDefault()}
                          onClick={() => openHit(hit)}
                          onMouseEnter={() => setActive(index)}
                          className={cn('flex cursor-pointer items-center gap-2.5 rounded-md px-2 py-1.5 text-sm', index === active && 'bg-muted')}
                        >
                          <MessageSquareText className="size-4 shrink-0 text-muted-foreground" aria-hidden />
                          <span className="min-w-0">
                            <span className="block truncate font-medium">{hit.title}</span>
                            {hit.subtitle && <span className="block truncate text-xs text-muted-foreground">{hit.subtitle}</span>}
                          </span>
                        </li>
                      )
                    })}
                  </ul>
                </li>
              )}
            </ul>
          )}
        </div>
      )}
    </div>
  )
}
