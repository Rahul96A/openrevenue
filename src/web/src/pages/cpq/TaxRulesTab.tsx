import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Pencil, Plus, Percent, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import { createTaxRule, deleteTaxRule, updateTaxRule, useListTaxRules } from '@/api/generated/endpoints/tax-rules/tax-rules'
import type { TaxRuleDto, TaxRuleInput } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { ConfirmDialog, Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'

/**
 * Simple rate table: the most specific active rule (country + region, then country) applies to a customer's
 * invoices. Not a tax engine — rates are demo values and should be checked with an adviser.
 */
export function TaxRulesTab({ canManage }: { canManage: boolean }) {
  const queryClient = useQueryClient()
  const rules = useListTaxRules()
  const [editing, setEditing] = useState<TaxRuleDto | 'new' | null>(null)
  const [deleting, setDeleting] = useState<TaxRuleDto | null>(null)
  const [pending, setPending] = useState(false)

  if (rules.isPending) return <Skeleton className="h-60 w-full" />
  if (rules.isError) return <ErrorState message="Could not load tax rules." onRetry={() => void rules.refetch()} />

  const refresh = () => invalidateApi(queryClient, '/api/tax-rules')

  return (
    <div className="space-y-4">
      <div className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
        <p className="max-w-2xl text-sm text-muted-foreground">
          Applied when invoices are issued, based on the customer company’s country and region. A region rule wins over a country-wide rule. Rates here are demo values, not tax advice.
        </p>
        {canManage && (
          <Button onClick={() => setEditing('new')}>
            <Plus aria-hidden /> Add tax rule
          </Button>
        )}
      </div>
      <Card className="overflow-hidden">
        <table className="w-full text-sm">
          <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
            <tr>
              <th scope="col" className="px-4 py-2.5 font-medium">Name</th>
              <th scope="col" className="px-4 py-2.5 font-medium">Applies to</th>
              <th scope="col" className="px-4 py-2.5 text-right font-medium">Rate</th>
              <th scope="col" className="hidden px-4 py-2.5 font-medium sm:table-cell">Pricing</th>
              {canManage && <th scope="col" className="px-4 py-2.5"><span className="sr-only">Actions</span></th>}
            </tr>
          </thead>
          <tbody className="divide-y">
            {rules.data.map((r) => (
              <tr key={r.id} className={r.isActive ? undefined : 'text-muted-foreground'}>
                <td className="px-4 py-3 font-medium">
                  {r.name} {!r.isActive && <Badge className="ml-1">Inactive</Badge>}
                </td>
                <td className="px-4 py-3">{r.region ? `${r.country} · ${r.region}` : `${r.country} (all regions)`}</td>
                <td className="px-4 py-3 text-right tabular-nums">{r.ratePercent}%</td>
                <td className="hidden px-4 py-3 sm:table-cell">{r.isInclusive ? 'Prices include tax' : 'Tax added on top'}</td>
                {canManage && (
                  <td className="px-4 py-3 text-right">
                    <Button variant="ghost" size="icon" aria-label={`Edit ${r.name}`} onClick={() => setEditing(r)}>
                      <Pencil />
                    </Button>
                    <Button variant="ghost" size="icon" aria-label={`Delete ${r.name}`} onClick={() => setDeleting(r)}>
                      <Trash2 />
                    </Button>
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
        {rules.data.length === 0 && (
          <div className="p-6">
            <EmptyState icon={<Percent />} title="No tax rules" description="Invoices are issued without tax until you add a rule." />
          </div>
        )}
      </Card>

      <Dialog open={editing !== null} onOpenChange={(open) => !open && setEditing(null)}>
        {editing !== null && (
          <DialogContent title={editing === 'new' ? 'Add tax rule' : `Edit ${editing.name}`}>
            <TaxRuleForm
              rule={editing === 'new' ? null : editing}
              onDone={() => setEditing(null)}
              onSave={async (input) => {
                if (editing === 'new') await createTaxRule(input)
                else await updateTaxRule(editing.id, input)
                await refresh()
                toast.success('Tax rule saved')
              }}
            />
          </DialogContent>
        )}
      </Dialog>
      <ConfirmDialog
        open={deleting !== null}
        onOpenChange={(open) => !open && setDeleting(null)}
        title={`Delete ${deleting?.name}?`}
        description="Existing invoices keep the tax they were issued with."
        pending={pending}
        onConfirm={async () => {
          if (!deleting) return
          setPending(true)
          try {
            await deleteTaxRule(deleting.id)
            await refresh()
            toast.success('Tax rule deleted')
            setDeleting(null)
          } catch (error) {
            toast.error(problemMessage(error))
          } finally {
            setPending(false)
          }
        }}
      />
    </div>
  )
}

function TaxRuleForm({ rule, onDone, onSave }: { rule: TaxRuleDto | null; onDone: () => void; onSave: (input: TaxRuleInput) => Promise<void> }) {
  const [name, setName] = useState(rule?.name ?? '')
  const [country, setCountry] = useState(rule?.country ?? '')
  const [region, setRegion] = useState(rule?.region ?? '')
  const [rate, setRate] = useState(rule ? String(rule.ratePercent) : '')
  const [isInclusive, setInclusive] = useState(rule?.isInclusive ?? false)
  const [isActive, setActive] = useState(rule?.isActive ?? true)
  const [saving, setSaving] = useState(false)
  const rateValue = Number(rate)
  const valid = name.trim() !== '' && /^[A-Za-z]{2}$/.test(country) && rate !== '' && rateValue >= 0 && rateValue <= 100

  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave({ name: name.trim(), country: country.toUpperCase(), region: region.trim() || null, ratePercent: rateValue, isInclusive, isActive })
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <Field label="Name" htmlFor="tr-name" hint="Shown on invoices, e.g. “UK VAT”">
        <Input id="tr-name" maxLength={100} value={name} onChange={(e) => setName(e.target.value)} autoFocus />
      </Field>
      <div className="grid gap-4 sm:grid-cols-3">
        <Field label="Country" htmlFor="tr-country" hint="2-letter code">
          <Input id="tr-country" maxLength={2} value={country} onChange={(e) => setCountry(e.target.value.toUpperCase())} />
        </Field>
        <Field label="Region (optional)" htmlFor="tr-region">
          <Input id="tr-region" maxLength={50} value={region} onChange={(e) => setRegion(e.target.value)} />
        </Field>
        <Field label="Rate (%)" htmlFor="tr-rate">
          <Input id="tr-rate" inputMode="decimal" value={rate} onChange={(e) => setRate(e.target.value.replace(/[^\d.]/g, ''))} />
        </Field>
      </div>
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={isInclusive} onChange={(e) => setInclusive(e.target.checked)} className="size-4 accent-[var(--color-primary)]" />
        Prices already include this tax
      </label>
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={isActive} onChange={(e) => setActive(e.target.checked)} className="size-4 accent-[var(--color-primary)]" />
        Active
      </label>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" disabled={!valid} loading={saving}>
          Save
        </Button>
      </DialogFooter>
    </form>
  )
}
