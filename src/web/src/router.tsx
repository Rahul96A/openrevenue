import { createRootRouteWithContext, createRoute, createRouter, Outlet, redirect } from '@tanstack/react-router'
import type { CompanySort, ContractStatus, QuoteStatus } from '@/api/generated/model'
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
import { ApprovalsPage } from '@/pages/cpq/ApprovalsPage'
import { CatalogPage, type CatalogTab } from '@/pages/cpq/CatalogPage'
import { QuoteBuilderPage } from '@/pages/cpq/QuoteBuilderPage'
import { QuotesPage, type QuotesSearch } from '@/pages/cpq/QuotesPage'
import { QUOTE_STATUSES } from '@/lib/cpq'
import { ContractsPage, type ContractsSearch } from '@/pages/contracts/ContractsPage'
import { ContractDetailPage } from '@/pages/contracts/ContractDetailPage'
import { PublicQuotePage } from '@/pages/public/PublicQuotePage'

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

const quotesRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/quotes',
  validateSearch: (s: Record<string, unknown>): QuotesSearch => ({
    search: str(s.search),
    status: QUOTE_STATUSES.includes(s.status as QuoteStatus) ? (s.status as QuoteStatus) : undefined,
    owner: str(s.owner),
    page: positiveInt(s.page),
  }),
  component: function QuotesRoute() {
    const search = quotesRoute.useSearch()
    const navigate = quotesRoute.useNavigate()
    return <QuotesPage search={search} onSearchChange={(next) => void navigate({ search: next, replace: true })} />
  },
})

const quoteRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/quotes/$quoteId',
  component: function QuoteRoute() {
    const { quoteId } = quoteRoute.useParams()
    return <QuoteBuilderPage key={quoteId} quoteId={quoteId} />
  },
})

const approvalsRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/approvals',
  component: ApprovalsPage,
})

const CATALOG_TABS: CatalogTab[] = ['products', 'price-books', 'guardrails', 'templates']
const catalogRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/catalog',
  validateSearch: (s: Record<string, unknown>): { tab?: CatalogTab } => ({
    tab: CATALOG_TABS.includes(s.tab as CatalogTab) ? (s.tab as CatalogTab) : undefined,
  }),
  component: function CatalogRoute() {
    const { tab } = catalogRoute.useSearch()
    const navigate = catalogRoute.useNavigate()
    return <CatalogPage tab={tab ?? 'products'} onTabChange={(next) => void navigate({ search: { tab: next }, replace: true })} />
  },
})

/** Customer-facing quote page (no login): the token in the URL is the credential. */
const publicQuoteRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/q/$token',
  component: function PublicQuoteRoute() {
    const { token } = publicQuoteRoute.useParams()
    return <PublicQuotePage token={token} />
  },
})

const CONTRACT_STATUSES: ContractStatus[] = ['Active', 'Expired', 'Terminated', 'Renewed']
const contractsRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/contracts',
  validateSearch: (s: Record<string, unknown>): ContractsSearch => ({
    view: s.view === 'calendar' ? 'calendar' : undefined,
    search: str(s.search),
    status: CONTRACT_STATUSES.includes(s.status as ContractStatus) ? (s.status as ContractStatus) : undefined,
    ending: [30, 60, 90, 180].includes(Number(s.ending)) ? Number(s.ending) : undefined,
    page: positiveInt(s.page),
  }),
  component: function ContractsRoute() {
    const search = contractsRoute.useSearch()
    const navigate = contractsRoute.useNavigate()
    return <ContractsPage search={search} onSearchChange={(next) => void navigate({ search: next, replace: true })} />
  },
})

const contractRoute = createRoute({
  getParentRoute: () => staffRoute,
  path: '/contracts/$contractId',
  component: function ContractRoute() {
    const { contractId } = contractRoute.useParams()
    return <ContractDetailPage key={contractId} contractId={contractId} />
  },
})

const routeTree = rootRoute.addChildren([
  loginRoute,
  publicQuoteRoute,
  appRoute.addChildren([
    homeRoute,
    staffRoute.addChildren([
      companiesRoute,
      companyRoute,
      contactsRoute,
      contactRoute,
      dealsRoute,
      dealRoute,
      quotesRoute,
      quoteRoute,
      approvalsRoute,
      catalogRoute,
      contractsRoute,
      contractRoute,
    ]),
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
