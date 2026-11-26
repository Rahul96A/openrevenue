import { useEffect, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { Plus, Search, Users } from 'lucide-react'
import { useListContacts } from '@/api/generated/endpoints/contacts/contacts'
import { ContactFormDialog } from '@/components/crm/ContactFormDialog'
import { OwnerSelect } from '@/components/crm/pickers'
import { Button } from '@/components/ui/button'
import { PageHeader, Pagination } from '@/components/ui/form'
import { useDebounced } from '@/lib/hooks'
import { Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'

export interface ContactsSearch {
  search?: string
  owner?: string
  page?: number
}

export function ContactsPage({ search, onSearchChange }: { search: ContactsSearch; onSearchChange: (next: ContactsSearch) => void }) {
  const navigate = useNavigate()
  const [text, setText] = useState(search.search ?? '')
  const debounced = useDebounced(text)
  const [creating, setCreating] = useState(false)

  useEffect(() => {
    if ((search.search ?? '') !== debounced) onSearchChange({ ...search, search: debounced || undefined, page: undefined })
  }, [debounced]) // eslint-disable-line react-hooks/exhaustive-deps

  const query = useListContacts(
    { search: search.search, ownerId: search.owner, page: search.page ?? 1, pageSize: 25 },
    { query: { placeholderData: (previous) => previous } },
  )

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader
        title="Contacts"
        description="People at your accounts."
        actions={
          <Button onClick={() => setCreating(true)}>
            <Plus aria-hidden /> New contact
          </Button>
        }
      />

      <div className="flex flex-col gap-2 sm:flex-row">
        <div className="relative flex-1">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input aria-label="Filter contacts" placeholder="Filter by name, email, title or company" value={text} onChange={(e) => setText(e.target.value)} className="pl-9" />
        </div>
        <OwnerSelect
          aria-label="Owner"
          placeholder="All owners"
          className="sm:w-48"
          value={search.owner ?? ''}
          onChange={(e) => onSearchChange({ ...search, owner: e.target.value || undefined, page: undefined })}
        />
      </div>

      {query.isError ? (
        <ErrorState message="Could not load contacts." onRetry={() => void query.refetch()} />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Name</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium md:table-cell">Title</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Company</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium lg:table-cell">Email</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium sm:table-cell">Owner</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {query.isPending
                  ? Array.from({ length: 10 }, (_, i) => (
                      <tr key={i}>
                        <td colSpan={5} className="px-4 py-3">
                          <Skeleton className="h-5 w-full" />
                        </td>
                      </tr>
                    ))
                  : query.data.items.map((contact) => (
                      <tr
                        key={contact.id}
                        className="cursor-pointer hover:bg-muted/40"
                        onClick={() => void navigate({ to: '/contacts/$contactId', params: { contactId: contact.id } })}
                      >
                        <td className="px-4 py-3">
                          <Link
                            to="/contacts/$contactId"
                            params={{ contactId: contact.id }}
                            className="font-medium hover:underline"
                            onClick={(e) => e.stopPropagation()}
                          >
                            {contact.fullName}
                          </Link>
                        </td>
                        <td className="hidden px-4 py-3 text-muted-foreground md:table-cell">{contact.jobTitle ?? '—'}</td>
                        <td className="px-4 py-3">
                          {contact.companyId ? (
                            <Link
                              to="/companies/$companyId"
                              params={{ companyId: contact.companyId }}
                              className="hover:underline"
                              onClick={(e) => e.stopPropagation()}
                            >
                              {contact.companyName}
                            </Link>
                          ) : (
                            <span className="text-muted-foreground">—</span>
                          )}
                        </td>
                        <td className="hidden px-4 py-3 text-muted-foreground lg:table-cell">{contact.email ?? '—'}</td>
                        <td className="hidden px-4 py-3 sm:table-cell">{contact.ownerName ?? <span className="text-muted-foreground">Unassigned</span>}</td>
                      </tr>
                    ))}
              </tbody>
            </table>
          </div>
          {!query.isPending && query.data.items.length === 0 && (
            <div className="p-6">
              <EmptyState icon={<Users />} title="No contacts match" description="Try a different search or owner." />
            </div>
          )}
        </Card>
      )}

      {query.data && (
        <Pagination
          page={query.data.page}
          totalPages={query.data.totalPages ?? 1}
          totalCount={query.data.totalCount}
          label={['contact', 'contacts']}
          onPageChange={(page) => onSearchChange({ ...search, page })}
        />
      )}

      <ContactFormDialog
        open={creating}
        onOpenChange={setCreating}
        onSaved={(saved) => void navigate({ to: '/contacts/$contactId', params: { contactId: saved.contact.id } })}
      />
    </div>
  )
}
