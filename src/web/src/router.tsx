import { createRootRouteWithContext, createRoute, createRouter, Outlet, redirect } from '@tanstack/react-router'
import type { CompanySort } from '@/api/generated/model'
import type { AuthContextValue } from '@/lib/auth'
import { ROLES } from '@/lib/roles'
import { AppShell } from '@/components/layout/AppShell'
import { LoginPage } from '@/pages/LoginPage'
import { HomePage } from '@/pages/HomePage'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { CompaniesPage, type CompaniesSearch } from '@/pages/crm/CompaniesPage'
import { CompanyDetailPage } from '@/pages/crm/CompanyDetailPage'
import { ContactsPage, type ContactsSearch } from '@/pages/crm/ContactsPage'
import { ContactDetailPage } from '@/pages/crm/ContactDetailPage'
import { DealsBoardPage, type DealsSearch } from '@/pages/crm/DealsBoardPage'
import { DealDetailPage } from '@/pages/crm/DealDetailPage'

export interface RouterContext {
  auth: AuthContextValue
}

const str = (v: unknown) => (typeof v === 'string' && v.trim() !== '' ? v : undefined)
const positiveInt = (v: unknown) => {
  const n = typeof v === 'number' ? v : typeof v === 'string' ? Number(v) : NaN
  return Number.isInteger(n) && n > 1 ? n : undefined
}

const rootRoute = createRootRouteWithContext<RouterContext>()({
  component: () => <Outlet />,
  notFoundComponent: NotFoundPage,
})

const loginRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/login',
  validateSearch: (search: Record<string, unknown>): { redirect?: string } => ({
    redirect: typeof search.redirect === 'string' && search.redirect.startsWith('/') ? search.redirect : undefined,
  }),
  beforeLoad: ({ context, search }) => {
    if (context.auth.isAuthenticated) throw redirect({ to: search.redirect ?? '/' })
  },
  component: LoginPage,
})

/** Authenticated layout: everything under it requires a session. */
const appRoute = createRoute({
  getParentRoute: () => rootRoute,
  id: 'app',
  beforeLoad: ({ context, location }) => {
    if (!context.auth.isAuthenticated) {
      throw redirect({ to: '/login', search: { redirect: location.href } })
    }
  },
  component: AppShell,
})

const homeRoute = createRoute({
  getParentRoute: () => appRoute,
  path: '/',
  component: HomePage,
})

/** CRM area: internal users only (customers use the portal). */
const staffRoute = createRoute({
  getParentRoute: () => appRoute,
  id: 'staff',
  beforeLoad: ({ context }) => {
    if (!context.auth.hasRole(ROLES.Admin, ROLES.SalesRep, ROLES.Finance)) throw redirect({ to: '/' })
  },
  component: () => <Outlet />,
})

const companiesRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/companies',
  validateSearch: (s: Record<string, unknown>): CompaniesSearch => ({
    search: str(s.search),
    owner: str(s.owner),
    sort: ['Name', 'Pipeline', 'Recent'].includes(s.sort as string) ? (s.sort as CompanySort) : undefined,
    page: positiveInt(s.page),
  }),
  component: function CompaniesRoute() {
    const search = companiesRoute.useSearch()
    const navigate = companiesRoute.useNavigate()
    return <CompaniesPage search={search} onSearchChange={(next) => void navigate({ search: next, replace: true })} />
  },
})

const companyRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/companies/$companyId',
  component: function CompanyRoute() {
    const { companyId } = companyRoute.useParams()
    return <CompanyDetailPage key={companyId} companyId={companyId} />
  },
})

const contactsRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/contacts',
  validateSearch: (s: Record<string, unknown>): ContactsSearch => ({ search: str(s.search), owner: str(s.owner), page: positiveInt(s.page) }),
  component: function ContactsRoute() {
    const search = contactsRoute.useSearch()
    const navigate = contactsRoute.useNavigate()
    return <ContactsPage search={search} onSearchChange={(next) => void navigate({ search: next, replace: true })} />
  },
})

const contactRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/contacts/$contactId',
  component: function ContactRoute() {
    const { contactId } = contactRoute.useParams()
    return <ContactDetailPage key={contactId} contactId={contactId} />
  },
})

const dealsRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/deals',
  validateSearch: (s: Record<string, unknown>): DealsSearch => ({ search: str(s.search), owner: str(s.owner) }),
  component: function DealsRoute() {
    const search = dealsRoute.useSearch()
    const navigate = dealsRoute.useNavigate()
    return <DealsBoardPage search={search} onSearchChange={(next) => void navigate({ search: next, replace: true })} />
  },
})

const dealRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/deals/$dealId',
  component: function DealRoute() {
    const { dealId } = dealRoute.useParams()
    return <DealDetailPage key={dealId} dealId={dealId} />
  },
})

const routeTree = rootRoute.addChildren([
  loginRoute,
  appRoute.addChildren([
    homeRoute,
    staffRoute.addChildren([companiesRoute, companyRoute, contactsRoute, contactRoute, dealsRoute, dealRoute]),
  ]),
])

export const router = createRouter({
  routeTree,
  context: { auth: undefined! },
  defaultPreload: 'intent',
  scrollRestoration: true,
})

declare module '@tanstack/react-router' {
  interface Register {
    router: typeof router
  }
}
