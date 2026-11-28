import { Link, Outlet } from '@tanstack/react-router'
import { LogOut } from 'lucide-react'
import { LogoMark } from '@/components/brand/Logo'
import { Button } from '@/components/ui/button'
import { useAuth } from '@/lib/auth'
import { useRealtimeUpdates } from '@/lib/realtime'
import { initials } from '@/lib/utils'
import { FloatingChat } from '@/components/ai/FloatingChat'
import { ThemeToggle } from './AppShell'

const LINKS = [
  { to: '/portal', label: 'Overview', exact: true },
  { to: '/portal/invoices', label: 'Invoices', exact: false },
] as const

/** Customer portal layout: a light, single-column shell branded with the vendor's workspace name. */
export function PortalShell() {
  const { user, logout } = useAuth()
  useRealtimeUpdates({ audience: 'customer' })

  return (
    <div className="min-h-dvh bg-muted/30">
      <a href="#main" className="sr-only z-50 rounded-md bg-primary px-3 py-2 text-primary-foreground focus:not-sr-only focus:fixed focus:left-3 focus:top-3">
        Skip to content
      </a>
      <header className="border-b bg-card">
        <div className="mx-auto flex h-16 max-w-5xl items-center gap-4 px-4 sm:px-6">
          <div className="min-w-0">
            <p className="truncate font-semibold">{user?.tenantName}</p>
            <p className="text-xs text-muted-foreground">Customer portal</p>
          </div>
          <nav aria-label="Portal" className="ml-4 flex gap-1">
            {LINKS.map((l) => (
              <Link
                key={l.to}
                to={l.to}
                activeOptions={{ exact: l.exact }}
                className="rounded-md px-3 py-1.5 text-sm text-muted-foreground hover:bg-muted hover:text-foreground"
                activeProps={{ className: 'bg-secondary !text-secondary-foreground font-medium' }}
              >
                {l.label}
              </Link>
            ))}
          </nav>
          <div className="ml-auto flex items-center gap-2">
            <ThemeToggle />
            <div className="hidden items-center gap-2 border-l pl-3 sm:flex">
              <div className="grid size-8 place-items-center rounded-full bg-secondary text-xs font-semibold text-secondary-foreground" aria-hidden>
                {initials(user?.displayName ?? '')}
              </div>
              <p className="text-sm font-medium">{user?.displayName}</p>
            </div>
            <Button variant="ghost" size="icon" onClick={logout} aria-label="Sign out" title="Sign out">
              <LogOut />
            </Button>
          </div>
        </div>
      </header>
      <main id="main" className="mx-auto max-w-5xl px-4 py-6 sm:px-6 sm:py-8">
        <Outlet />
      </main>
      <FloatingChat
        label="Billing assistant"
        title="Billing assistant"
        description="Ask about invoices and payments. Payments and emails only happen when you click to confirm."
        endpoint="/api/portal/chat"
        latestUrl="/api/portal/chat/latest"
        suggestions={['What do I owe?', "Send me last month's invoice", 'Pay my oldest open invoice']}
      />
      <footer className="mx-auto flex max-w-5xl items-center gap-1.5 px-4 pb-24 text-xs text-muted-foreground sm:px-6">
        <LogoMark className="size-4" /> Powered by OpenRevenue
      </footer>
    </div>
  )
}
