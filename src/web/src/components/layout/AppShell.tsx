import { useState } from 'react'
import { Link, Outlet } from '@tanstack/react-router'
import { BadgeCheck, BarChart3, Building2, Inbox, Mail, Plug, FileText, ScrollText, Handshake, Home, LogOut, Menu, Monitor, Moon, Package, Receipt, Repeat, Sparkles, Sun, Users, X, type LucideIcon } from 'lucide-react'
import { useListPendingApprovals } from '@/api/generated/endpoints/quotes/quotes'
import { useGetSystemInfo } from '@/api/generated/endpoints/system/system'
import { useGetAiBudget } from '@/api/generated/endpoints/ai/ai'
import { AssistantPanel, AssistantProvider, useAssistant } from '@/components/ai/AssistantPanel'
import { Logo } from '@/components/brand/Logo'
import { GlobalSearch } from '@/components/crm/GlobalSearch'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/primitives'
import { useAuth } from '@/lib/auth'
import { useRealtimeUpdates } from '@/lib/realtime'
import { ROLE_LABELS, ROLES } from '@/lib/roles'
import { useTheme, type Theme } from '@/lib/theme'
import { cn, initials } from '@/lib/utils'

interface NavItem {
  to: string
  label: string
  icon: LucideIcon
  /** Roles allowed to see the item; omitted = every signed-in user. */
  roles?: string[]
  /** Shows a live count badge (approvals inbox). */
  badge?: 'approvals'
  /** Only shown when the server captures emails in the Outbox (hosted demo). */
  outboxOnly?: boolean
}

const STAFF = [ROLES.Admin, ROLES.SalesRep, ROLES.Finance]

/** Navigation grows with each delivery phase (CPQ, billing, reporting, AI). */
const NAV_ITEMS: NavItem[] = [
  { to: '/', label: 'Home', icon: Home },
  { to: '/deals', label: 'Deals', icon: Handshake, roles: STAFF },
  { to: '/companies', label: 'Companies', icon: Building2, roles: STAFF },
  { to: '/contacts', label: 'Contacts', icon: Users, roles: STAFF },
  { to: '/quotes', label: 'Quotes', icon: FileText, roles: STAFF },
  { to: '/contracts', label: 'Contracts', icon: ScrollText, roles: STAFF },
  { to: '/subscriptions', label: 'Subscriptions', icon: Repeat, roles: STAFF },
  { to: '/invoices', label: 'Invoices', icon: Receipt, roles: STAFF },
  { to: '/reports', label: 'Reports', icon: BarChart3, roles: STAFF },
  { to: '/collections', label: 'Collections', icon: Inbox, roles: [ROLES.Admin, ROLES.Finance] },
  { to: '/approvals', label: 'Approvals', icon: BadgeCheck, roles: [ROLES.Admin, ROLES.Finance], badge: 'approvals' },
  { to: '/catalog', label: 'Catalog', icon: Package, roles: STAFF },
  { to: '/integrations', label: 'Integrations', icon: Plug, roles: STAFF },
  { to: '/outbox', label: 'Outbox', icon: Mail, roles: STAFF, outboxOnly: true },
]

export function AppShell() {
  return (
    <AssistantProvider>
      <AppShellInner />
    </AssistantProvider>
  )
}

function AppShellInner() {
  const { user, hasRole } = useAuth()
  const [mobileOpen, setMobileOpen] = useState(false)
  const { data: system } = useGetSystemInfo({ query: { staleTime: 5 * 60_000 } })
  const items = NAV_ITEMS.filter((item) => (!item.roles || hasRole(...item.roles)) && (!item.outboxOnly || system?.emailOutbox))
  const isStaff = hasRole(...STAFF)
  useRealtimeUpdates({ audience: 'staff' })

  return (
    <div className="flex min-h-dvh">
      <a
        href="#main"
        className="sr-only z-50 rounded-md bg-primary px-3 py-2 text-primary-foreground focus:not-sr-only focus:fixed focus:left-3 focus:top-3"
      >
        Skip to content
      </a>

      {mobileOpen && <div className="fixed inset-0 z-30 bg-black/40 lg:hidden" onClick={() => setMobileOpen(false)} aria-hidden />}

      <aside
        className={cn(
          'fixed inset-y-0 left-0 z-40 flex w-64 flex-col bg-sidebar text-sidebar-foreground transition-transform lg:static lg:translate-x-0',
          mobileOpen ? 'translate-x-0' : '-translate-x-full',
        )}
        aria-label="Primary"
      >
        <div className="flex h-16 items-center justify-between px-5">
          <Logo inverted />
          <Button
            variant="ghost"
            size="icon"
            className="text-sidebar-foreground hover:bg-sidebar-active lg:hidden"
            onClick={() => setMobileOpen(false)}
            aria-label="Close navigation"
          >
            <X />
          </Button>
        </div>
        <nav className="flex-1 space-y-1 px-3 py-2">
          {items.map((item) => (
            <Link
              key={item.to}
              to={item.to}
              onClick={() => setMobileOpen(false)}
              className="flex items-center gap-3 rounded-md px-3 py-2 text-sm text-sidebar-muted transition-colors hover:bg-sidebar-active hover:text-sidebar-foreground"
              activeProps={{ className: 'bg-sidebar-active !text-sidebar-foreground font-medium' }}
              activeOptions={{ exact: item.to === '/' }}
            >
              <item.icon className="size-4" aria-hidden />
              <span className="flex-1">{item.label}</span>
              {item.badge === 'approvals' && <ApprovalsCount />}
            </Link>
          ))}
        </nav>
        <div className="border-t border-white/10 p-4 text-xs text-sidebar-muted">
          <p className="font-medium text-sidebar-foreground">{user?.tenantName}</p>
          <p>Workspace</p>
        </div>
      </aside>

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-20 flex h-16 items-center gap-3 border-b bg-background/85 px-4 backdrop-blur sm:px-6">
          <Button variant="ghost" size="icon" className="lg:hidden" onClick={() => setMobileOpen(true)} aria-label="Open navigation">
            <Menu />
          </Button>
          <div className="flex flex-1 items-center">{isStaff && <GlobalSearch />}</div>
          {isStaff && <AskAiButton />}
          {hasRole(ROLES.Admin) ? <AiSpendBadge /> : <AiModeBadge />}
          <ThemeToggle />
          <UserMenu />
        </header>
        <main id="main" className="flex-1 p-4 sm:p-6 lg:p-8">
          <Outlet />
        </main>
        {isStaff && <AssistantPanel />}
      </div>
    </div>
  )
}

/** Live count of approval steps waiting on the signed-in user. */
function ApprovalsCount() {
  const { data } = useListPendingApprovals({ query: { refetchInterval: 60_000 } })
  if (!data || data.length === 0) return null
  return (
    <span className="rounded-full bg-accent px-1.5 text-[11px] font-semibold text-accent-foreground" aria-label={`${data.length} waiting`}>
      {data.length}
    </span>
  )
}

function AskAiButton() {
  const { open, show, close } = useAssistant()
  return (
    <Button variant={open ? 'secondary' : 'outline'} size="sm" onClick={() => (open ? close() : show('quote-copilot'))} aria-pressed={open}>
      <Sparkles aria-hidden /> <span className="hidden sm:inline">Ask AI</span>
    </Button>
  )
}

/** Admins see AI spend against the hard total cap (refreshed every minute). */
function AiSpendBadge() {
  const { data } = useGetAiBudget({ query: { refetchInterval: 60_000 } })
  if (!data) return null
  const isMock = data.mode.toLowerCase() === 'mock'
  const exhausted = data.spentTodayUsd >= data.dailyCapUsd || data.spentTotalUsd >= data.totalCapUsd
  const money = (v: number) => '$' + v.toFixed(2)
  return (
    <Badge
      className="hidden md:inline-flex"
      tone={exhausted ? 'danger' : isMock ? 'neutral' : 'accent'}
      title={(isMock ? 'Mock mode: no Azure OpenAI calls. ' : 'Model ' + data.chatModel + '. ') + 'Today ' + money(data.spentTodayUsd) + ' of ' + money(data.dailyCapUsd) + ' · ' + data.callsToday + ' calls (' + data.cacheHitsToday + ' cached)'}
    >
      <Sparkles className="size-3" aria-hidden />
      AI spend: {money(data.spentTotalUsd)} / {money(data.totalCapUsd)}
      {isMock && <span className="opacity-70">· mock</span>}
    </Badge>
  )
}

/** Shows whether AI runs against Azure OpenAI or the zero-cost mock (non-admin staff). */
function AiModeBadge() {
  const { data } = useGetSystemInfo({ query: { staleTime: 5 * 60_000 } })
  if (!data) return null
  const isMock = data.aiMode.toLowerCase() === 'mock'
  return (
    <Badge className="hidden md:inline-flex" tone={isMock ? 'neutral' : 'accent'} title={isMock ? 'AI responses are mocked — $0 spend' : 'AI calls Azure OpenAI'}>
      <Sparkles className="size-3" aria-hidden />
      AI: {isMock ? 'Mock' : 'Azure'}
    </Badge>
  )
}

const THEME_ORDER: Theme[] = ['light', 'dark', 'system']
const THEME_META: Record<Theme, { icon: LucideIcon; label: string }> = {
  light: { icon: Sun, label: 'Light theme' },
  dark: { icon: Moon, label: 'Dark theme' },
  system: { icon: Monitor, label: 'System theme' },
}

export function ThemeToggle() {
  const { theme, setTheme } = useTheme()
  const next = THEME_ORDER[(THEME_ORDER.indexOf(theme) + 1) % THEME_ORDER.length]
  const Icon = THEME_META[theme].icon
  return (
    <Button
      variant="ghost"
      size="icon"
      onClick={() => setTheme(next)}
      aria-label={`${THEME_META[theme].label} (switch to ${THEME_META[next].label.toLowerCase()})`}
      title={THEME_META[theme].label}
    >
      <Icon />
    </Button>
  )
}

function UserMenu() {
  const { user, logout } = useAuth()
  if (!user) return null
  const role = user.roles[0]
  return (
    <div className="flex items-center gap-3 border-l pl-3">
      <div
        className="grid size-8 place-items-center rounded-full bg-secondary text-xs font-semibold text-secondary-foreground"
        aria-hidden
      >
        {initials(user.displayName)}
      </div>
      <div className="hidden text-sm leading-tight sm:block">
        <p className="font-medium">{user.displayName}</p>
        <p className="text-xs text-muted-foreground">{role ? ROLE_LABELS[role] ?? role : ''}</p>
      </div>
      <Button variant="ghost" size="icon" onClick={logout} aria-label="Sign out" title="Sign out">
        <LogOut />
      </Button>
    </div>
  )
}
