import { useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, ExternalLink, Pencil, Plus, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import { deleteCompany, useGetCompany } from '@/api/generated/endpoints/companies/companies'
import { ApiError } from '@/api/http'
import { ActivityTimeline } from '@/components/crm/ActivityTimeline'
import { AccountSignalsCard } from '@/components/ai/AccountSignalsCard'
import { CompanyFormDialog } from '@/components/crm/CompanyFormDialog'
import { ContactFormDialog } from '@/components/crm/ContactFormDialog'
import { DealFormDialog } from '@/components/crm/DealFormDialog'
import { CompanyContractsCard } from '@/components/cpq/ContractCards'
import { StageBadge } from '@/components/crm/pickers'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/dialog'
import { Badge, Card, CardContent, CardHeader, CardTitle, EmptyState, ErrorState, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { formatDate, formatMoney } from '@/lib/format'
import { NotFoundPage } from '@/pages/NotFoundPage'

export function CompanyDetailPage({ companyId }: { companyId: string }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const company = useGetCompany(companyId)
  const [editing, setEditing] = useState(false)
  const [addingContact, setAddingContact] = useState(false)
  const [addingDeal, setAddingDeal] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [deleting, setDeleting] = useState(false)

  if (company.isError && company.error instanceof ApiError && company.error.status === 404) return <NotFoundPage />
  if (company.isError) return <ErrorState message="Could not load this company." onRetry={() => void company.refetch()} />
  if (company.isPending) return <DetailSkeleton />

  const c = company.data
  const openDeals = c.deals.filter((d) => d.stage !== 'ClosedWon' && d.stage !== 'ClosedLost')
  const pipeline = openDeals.reduce((sum, d) => sum + d.amount, 0)

  const remove = async () => {
    setDeleting(true)
    try {
      await deleteCompany(c.id)
      await invalidateApi(queryClient, '/api/companies', '/api/contacts', '/api/deals', '/api/search', '/api/crm')
      toast.success(`${c.name} deleted`)
      await navigate({ to: '/companies' })
    } catch (error) {
      toast.error(problemMessage(error))
      setConfirmDelete(false)
    } finally {
      setDeleting(false)
    }
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/companies" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Companies
      </Link>

      <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <h1 className="text-2xl font-semibold tracking-tight">{c.name}</h1>
          <div className="mt-2 flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
            {c.industry && <Badge tone="primary">{c.industry}</Badge>}
            {c.website && (
              <a href={c.website} target="_blank" rel="noreferrer noopener" className="inline-flex items-center gap-1 text-primary hover:underline">
                {c.domain ?? c.website} <ExternalLink className="size-3" aria-hidden />
              </a>
            )}
            <span>Owner: {c.ownerName ?? 'Unassigned'}</span>
          </div>
        </div>
        <div className="flex gap-2">
          <Button variant="outline" onClick={() => setEditing(true)}>
            <Pencil aria-hidden /> Edit
          </Button>
          <Button variant="outline" onClick={() => setConfirmDelete(true)} aria-label="Delete company">
            <Trash2 aria-hidden />
          </Button>
        </div>
      </div>

      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        <Stat label="Open pipeline" value={formatMoney(pipeline)} />
        <Stat label="Open deals" value={String(openDeals.length)} />
        <Stat label="Won deals" value={String(c.deals.filter((d) => d.stage === 'ClosedWon').length)} />
        <Stat label="Contacts" value={String(c.contacts.length)} />
      </dl>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.3fr)]">
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>About</CardTitle>
            </CardHeader>
            <CardContent>
              <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2 text-sm">
                <Row label="Location" value={[c.city, c.region, c.country].filter(Boolean).join(', ')} />
                <Row label="Employees" value={c.employeeCount?.toLocaleString()} />
                <Row label="Annual revenue" value={c.annualRevenue ? formatMoney(c.annualRevenue) : undefined} />
                <Row label="Phone" value={c.phone} />
                <Row label="Created" value={formatDate(c.createdAt)} />
              </dl>
              {c.description && <p className="mt-4 text-sm text-muted-foreground">{c.description}</p>}
            </CardContent>
          </Card>

          <Card>
            <CardHeader className="flex-row items-center justify-between">
              <CardTitle>Deals</CardTitle>
              <Button size="sm" variant="outline" onClick={() => setAddingDeal(true)}>
                <Plus aria-hidden /> Deal
              </Button>
            </CardHeader>
            <CardContent>
              {c.deals.length === 0 ? (
                <EmptyState title="No deals yet" />
              ) : (
                <ul className="divide-y">
                  {c.deals.map((deal) => (
                    <li key={deal.id} className="flex items-center justify-between gap-3 py-2.5">
                      <div className="min-w-0">
                        <Link to="/deals/$dealId" params={{ dealId: deal.id }} className="block truncate text-sm font-medium hover:underline">
                          {deal.name}
                        </Link>
                        <div className="mt-1 flex items-center gap-2 text-xs text-muted-foreground">
                          <StageBadge stage={deal.stage} />
                          {deal.closeDate && <span className={deal.isOverdue ? 'text-destructive' : ''}>Close {formatDate(deal.closeDate)}</span>}
                        </div>
                      </div>
                      <span className="text-sm font-medium tabular-nums">{formatMoney(deal.amount, deal.currency)}</span>
                    </li>
                  ))}
                </ul>
              )}
            </CardContent>
          </Card>

          <CompanyContractsCard companyId={c.id} />

          <Card>
            <CardHeader className="flex-row items-center justify-between">
              <CardTitle>Contacts</CardTitle>
              <Button size="sm" variant="outline" onClick={() => setAddingContact(true)}>
                <Plus aria-hidden /> Contact
              </Button>
            </CardHeader>
            <CardContent>
              {c.contacts.length === 0 ? (
                <EmptyState title="No contacts yet" />
              ) : (
                <ul className="divide-y">
                  {c.contacts.map((contact) => (
                    <li key={contact.id} className="py-2.5">
                      <Link to="/contacts/$contactId" params={{ contactId: contact.id }} className="text-sm font-medium hover:underline">
                        {contact.fullName}
                      </Link>
                      <p className="text-xs text-muted-foreground">{[contact.jobTitle, contact.email].filter(Boolean).join(' · ')}</p>
                    </li>
                  ))}
                </ul>
              )}
            </CardContent>
          </Card>
        </div>

        <div className="space-y-5">
          <AccountSignalsCard companyId={c.id} />
          <ActivityTimeline target={{ companyId: c.id }} />
        </div>
      </div>

      <CompanyFormDialog open={editing} onOpenChange={setEditing} company={c} />
      <ContactFormDialog open={addingContact} onOpenChange={setAddingContact} defaultCompanyId={c.id} />
      <DealFormDialog open={addingDeal} onOpenChange={setAddingDeal} defaultCompanyId={c.id} />
      <ConfirmDialog
        open={confirmDelete}
        onOpenChange={setConfirmDelete}
        title={`Delete ${c.name}?`}
        description="Its contacts and open deals are removed too. Companies with won deals can't be deleted."
        onConfirm={() => void remove()}
        pending={deleting}
      />
    </div>
  )
}

export function Stat({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-xl border bg-card px-4 py-3">
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="mt-1 text-lg font-semibold tabular-nums">{value}</dd>
    </div>
  )
}

export function Row({ label, value }: { label: string; value?: string | null }) {
  return (
    <>
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 truncate">{value || '—'}</dd>
    </>
  )
}

export function DetailSkeleton() {
  return (
    <div className="mx-auto max-w-7xl space-y-5" aria-label="Loading">
      <Skeleton className="h-4 w-24" />
      <Skeleton className="h-8 w-72" />
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        {[0, 1, 2, 3].map((i) => (
          <Skeleton key={i} className="h-16" />
        ))}
      </div>
      <div className="grid gap-5 lg:grid-cols-2">
        <Skeleton className="h-80" />
        <Skeleton className="h-80" />
      </div>
    </div>
  )
}
