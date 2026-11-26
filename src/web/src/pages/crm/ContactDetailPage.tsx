import { useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Mail, Pencil, Phone, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import { deleteContact, useGetContact } from '@/api/generated/endpoints/contacts/contacts'
import { ApiError } from '@/api/http'
import { ActivityTimeline } from '@/components/crm/ActivityTimeline'
import { ContactFormDialog } from '@/components/crm/ContactFormDialog'
import { StageBadge } from '@/components/crm/pickers'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/dialog'
import { Card, CardContent, CardHeader, CardTitle, EmptyState, ErrorState } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { formatDate, formatMoney } from '@/lib/format'
import { initials } from '@/lib/utils'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { DetailSkeleton, Row } from './CompanyDetailPage'

export function ContactDetailPage({ contactId }: { contactId: string }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const query = useGetContact(contactId)
  const [editing, setEditing] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [deleting, setDeleting] = useState(false)

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this contact." onRetry={() => void query.refetch()} />
  if (query.isPending) return <DetailSkeleton />

  const { contact, deals } = query.data

  const remove = async () => {
    setDeleting(true)
    try {
      await deleteContact(contact.id)
      await invalidateApi(queryClient, '/api/contacts', '/api/companies', '/api/deals', '/api/search')
      toast.success(`${contact.fullName} deleted`)
      await navigate({ to: '/contacts' })
    } catch (error) {
      toast.error(problemMessage(error))
      setConfirmDelete(false)
    } finally {
      setDeleting(false)
    }
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/contacts" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Contacts
      </Link>

      <div className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
        <div className="flex items-center gap-4">
          <div className="grid size-14 place-items-center rounded-full bg-secondary text-lg font-semibold text-secondary-foreground" aria-hidden>
            {initials(contact.fullName)}
          </div>
          <div>
            <h1 className="text-2xl font-semibold tracking-tight">{contact.fullName}</h1>
            <p className="text-sm text-muted-foreground">
              {contact.jobTitle ?? 'No title'}
              {contact.companyId && (
                <>
                  {' at '}
                  <Link to="/companies/$companyId" params={{ companyId: contact.companyId }} className="text-primary hover:underline">
                    {contact.companyName}
                  </Link>
                </>
              )}
            </p>
          </div>
        </div>
        <div className="flex gap-2">
          {contact.email && (
            <Button variant="outline" asChild>
              <a href={`mailto:${contact.email}`}>
                <Mail aria-hidden /> Email
              </a>
            </Button>
          )}
          <Button variant="outline" onClick={() => setEditing(true)}>
            <Pencil aria-hidden /> Edit
          </Button>
          <Button variant="outline" onClick={() => setConfirmDelete(true)} aria-label="Delete contact">
            <Trash2 aria-hidden />
          </Button>
        </div>
      </div>

      <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.3fr)]">
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Details</CardTitle>
            </CardHeader>
            <CardContent>
              <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2 text-sm">
                <Row label="Email" value={contact.email} />
                <Row label="Phone" value={contact.phone} />
                <Row label="Owner" value={contact.ownerName ?? 'Unassigned'} />
                <Row label="Created" value={formatDate(contact.createdAt)} />
              </dl>
              {contact.phone && (
                <a href={`tel:${contact.phone}`} className="mt-3 inline-flex items-center gap-1 text-sm text-primary hover:underline">
                  <Phone className="size-3.5" aria-hidden /> Call
                </a>
              )}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Deals as primary contact</CardTitle>
            </CardHeader>
            <CardContent>
              {deals.length === 0 ? (
                <EmptyState title="Not the primary contact on any deal" />
              ) : (
                <ul className="divide-y">
                  {deals.map((deal) => (
                    <li key={deal.id} className="flex items-center justify-between gap-3 py-2.5">
                      <div className="min-w-0">
                        <Link to="/deals/$dealId" params={{ dealId: deal.id }} className="block truncate text-sm font-medium hover:underline">
                          {deal.name}
                        </Link>
                        <StageBadge stage={deal.stage} className="mt-1" />
                      </div>
                      <span className="text-sm font-medium tabular-nums">{formatMoney(deal.amount, deal.currency)}</span>
                    </li>
                  ))}
                </ul>
              )}
            </CardContent>
          </Card>
        </div>

        <ActivityTimeline target={{ contactId: contact.id }} />
      </div>

      <ContactFormDialog open={editing} onOpenChange={setEditing} contact={contact} />
      <ConfirmDialog
        open={confirmDelete}
        onOpenChange={setConfirmDelete}
        title={`Delete ${contact.fullName}?`}
        description="They will be unlinked from any deals. Timeline entries are kept."
        onConfirm={() => void remove()}
        pending={deleting}
      />
    </div>
  )
}
