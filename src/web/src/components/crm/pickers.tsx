import { useListCompanies } from '@/api/generated/endpoints/companies/companies'
import { useListContacts } from '@/api/generated/endpoints/contacts/contacts'
import { useListTeam } from '@/api/generated/endpoints/team/team'
import type { DealStage } from '@/api/generated/model'
import { Select } from '@/components/ui/form'
import { stageMeta } from '@/lib/crm'
import { cn } from '@/lib/utils'

type SelectProps = Omit<React.SelectHTMLAttributes<HTMLSelectElement>, 'children'>

export function StageBadge({ stage, className }: { stage: DealStage; className?: string }) {
  const meta = stageMeta(stage)
  return (
    <span className={cn('inline-flex items-center gap-1.5 whitespace-nowrap rounded-full bg-muted px-2 py-0.5 text-xs font-medium', className)}>
      <span className={cn('size-2 rounded-full', meta.dot)} aria-hidden />
      {meta.label}
    </span>
  )
}

/** Team members who can own records. Empty value = unassigned. */
export function OwnerSelect({ allowUnassigned = true, placeholder, ...props }: SelectProps & { allowUnassigned?: boolean; placeholder?: string }) {
  const team = useListTeam({ query: { staleTime: 5 * 60_000 } })
  return (
    <Select {...props} disabled={props.disabled || team.isPending}>
      {allowUnassigned && <option value="">{placeholder ?? 'Unassigned'}</option>}
      {team.data?.map((user) => (
        <option key={user.id} value={user.id}>
          {user.displayName}
        </option>
      ))}
    </Select>
  )
}

export function CompanySelect({ placeholder = 'Select a company…', ...props }: SelectProps & { placeholder?: string }) {
  const companies = useListCompanies({ pageSize: 100, sort: 'Name' }, { query: { staleTime: 60_000 } })
  return (
    <Select {...props} disabled={props.disabled || companies.isPending}>
      <option value="">{companies.isPending ? 'Loading…' : placeholder}</option>
      {companies.data?.items.map((company) => (
        <option key={company.id} value={company.id}>
          {company.name}
        </option>
      ))}
    </Select>
  )
}

export function ContactSelect({ companyId, ...props }: SelectProps & { companyId?: string | null }) {
  const contacts = useListContacts({ companyId: companyId ?? undefined, pageSize: 100 }, { query: { enabled: !!companyId } })
  return (
    <Select {...props} disabled={props.disabled || !companyId || contacts.isPending}>
      <option value="">{companyId ? 'No primary contact' : 'Choose a company first'}</option>
      {contacts.data?.items.map((contact) => (
        <option key={contact.id} value={contact.id}>
          {contact.fullName}
          {contact.jobTitle ? ` — ${contact.jobTitle}` : ''}
        </option>
      ))}
    </Select>
  )
}
