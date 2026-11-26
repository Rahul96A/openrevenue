import { useEffect, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { Building2, Plus, Search } from 'lucide-react'
import { useListCompanies } from '@/api/generated/endpoints/companies/companies'
import type { CompanySort } from '@/api/generated/model'
import { CompanyFormDialog } from '@/components/crm/CompanyFormDialog'
import { OwnerSelect } from '@/components/crm/pickers'
import { Button } from '@/components/ui/button'
import { PageHeader, Pagination, Select } from '@/components/ui/form'
import { useDebounced } from '@/lib/hooks'
import { Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { formatCompactMoney } from '@/lib/format'

export interface CompaniesSearch {
  search?: string
  owner?: string
  sort?: CompanySort
  page?: number
}

export function CompaniesPage({ search, onSearchChange }: { search: CompaniesSearch; onSearchChange: (next: CompaniesSearch) => void }) {
  const navigate = useNavigate()
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)
  const [creating, setCreating] = useState(false)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined, page: undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const query = useListCompanies(
    { search: search.search, ownerId: search.owner, sort: search.sort ?? 'Name', page: search.page ?? 1, pageSize: 20 },
    { query: { placeholderData: (previous) => previous } },
  )

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader
        title="Companies"
        description="Accounts you sell to, with open pipeline at a glance."
        actions={
          <Button onClick={() => setCreating(true)}>
            <Plus aria-hidden /> New company
          </Button>
        }
      />

      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter companies" placeholder="Filter by name, domain, industry or city" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <OwnerSelect
          aria-label="Owner"
          placeholder="All owners"
          className="sm:w-48"
          value={search.owner ?? ''}
          onChange={(e) => onSearchChange({ ...search, owner: e.target.value || undefined, page: undefined })}
        />
        <Select aria-label="Sort" className="sm:w-48" value={search.sort ?? 'Name'} onChange={(e) => onSearchChange({ ...search, sort: e.target.value as CompanySort, page: undefined })}>
          <option value="Name">Name A–Z</option>
          <option value="Pipeline">Largest open pipeline</option>
          <option value="Recent">Recently added</option>
        </Select>
      </div>

      {query.isError ? (
        <ErrorState message="Could not load companies." onRetry={() => void query.refetch()} />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Company</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium lg:table-cell">Industry</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium xl:table-cell">Location</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium md:table-cell">Owner</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">Contacts</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">Open deals</th>
                  <th scope="col" className="whitespace-nowrap px-4 py-2.5 text-right font-medium">Pipeline</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {query.isPending
                  ? Array.from({ length: 8 }, (_, i) => (
                      <tr key={i}>
                        <td colSpan={7} className="px-4 py-3">
                          <Skeleton className="h-5 w-full" />
                        </td>
                      </tr>
                    ))
                  : query.data.items.map((company) => (
                      <tr
                        key={company.id}
                        className="cursor-pointer hover:bg-muted/40"
                        onClick={() => void navigate({ to: '/companies/$companyId', params: { companyId: company.id } })}
                      >
                        <td className="px-4 py-3">
                          <Link
                            to="/companies/$companyId"
                            params={{ companyId: company.id }}
                            className="font-medium hover:underline"
                            onClick={(e) => e.stopPropagation()}
                          >
                            {company.name}
                          </Link>
                          {company.domain && <p className="text-xs text-muted-foreground">{company.domain}</p>}
                        </td>
                        <td className="hidden px-4 py-3 text-muted-foreground lg:table-cell">{company.industry ?? '—'}</td>
                        <td className="hidden whitespace-nowrap px-4 py-3 text-muted-foreground xl:table-cell">
                          {[company.city, company.country].filter(Boolean).join(', ') || '—'}
                        </td>
                        <td className="hidden whitespace-nowrap px-4 py-3 md:table-cell">{company.ownerName ?? <span className="text-muted-foreground">Unassigned</span>}</td>
                        <td className="px-4 py-3 text-right tabular-nums">{company.contactCount}</td>
                        <td className="px-4 py-3 text-right tabular-nums">{company.openDealCount}</td>
                        <td className="px-4 py-3 text-right font-medium tabular-nums">
                          {company.openPipelineAmount > 0 ? formatCompactMoney(company.openPipelineAmount) : '—'}
                        </td>
                      </tr>
                    ))}
              </tbody>
            </table>
          </div>
          {!query.isPending && query.data.items.length === 0 && (
            <div className="p-6">
              <EmptyState
                icon={<Building2 />}
                title={search.search || search.owner ? 'No companies match these filters' : 'No companies yet'}
                description={search.search || search.owner ? 'Try a different search or owner.' : 'Add your first account to start tracking deals.'}
              />
            </div>
          )}
        </Card>
      )}

      {query.data && (
        <Pagination
          page={query.data.page}
          totalPages={query.data.totalPages ?? 1}
          totalCount={query.data.totalCount}
          label={['company', 'companies']}
          onPageChange={(page) => onSearchChange({ ...search, page })}
        />
      )}

      <CompanyFormDialog
        open={creating}
        onOpenChange={setCreating}
        onSaved={(company) => void navigate({ to: '/companies/$companyId', params: { companyId: company.id } })}
      />
    </div>
  )
}
