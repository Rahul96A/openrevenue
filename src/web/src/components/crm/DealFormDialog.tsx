import { useEffect } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { zodResolver } from '@hookform/resolvers/zod'
import { z } from 'zod'
import { useQueryClient } from '@tanstack/react-query'
import { toast } from 'sonner'
import { createDeal, updateDeal } from '@/api/generated/endpoints/deals/deals'
import type { DealDetailDto, DealStage } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select, Textarea } from '@/components/ui/form'
import { fieldAria } from '@/lib/hooks'
import { Input } from '@/components/ui/primitives'
import { applyFieldErrors, emptyToNull, invalidateApi, problemMessage } from '@/lib/api-helpers'
import { STAGES } from '@/lib/crm'
import { CompanySelect, ContactSelect, OwnerSelect } from './pickers'

const schema = z.object({
  name: z.string().trim().min(1, 'Deal name is required').max(200),
  companyId: z.string().min(1, 'Choose a company'),
  primaryContactId: z.string(),
  ownerId: z.string(),
  amount: z.string().refine((v) => /^\d+(\.\d{1,2})?$/.test(v.trim()), 'Enter an amount, e.g. 12500'),
  closeDate: z.string(),
  stage: z.string(),
  description: z.string().max(4000),
})
type FormValues = z.infer<typeof schema>
const FIELDS = Object.keys(schema.shape)

function toForm(deal?: DealDetailDto, defaultCompanyId?: string): FormValues {
  return {
    name: deal?.deal.name ?? '',
    companyId: deal?.deal.companyId ?? defaultCompanyId ?? '',
    primaryContactId: deal?.deal.primaryContactId ?? '',
    ownerId: deal?.deal.ownerId ?? '',
    amount: deal ? String(deal.deal.amount) : '',
    closeDate: deal?.deal.closeDate ?? '',
    stage: deal?.deal.stage ?? 'Qualification',
    description: deal?.description ?? '',
  }
}

export function DealFormDialog({
  open,
  onOpenChange,
  deal,
  defaultCompanyId,
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  deal?: DealDetailDto
  defaultCompanyId?: string
  onSaved?: (deal: DealDetailDto) => void
}) {
  const queryClient = useQueryClient()
  const {
    register,
    handleSubmit,
    reset,

    setValue,
    control,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: toForm(deal, defaultCompanyId) })

  useEffect(() => {
    if (open) reset(toForm(deal, defaultCompanyId))
  }, [open, deal, defaultCompanyId, reset])

  const companyId = useWatch({ control, name: 'companyId' })
  const companyField = register('companyId')

  const onSubmit = handleSubmit(async (values) => {
    const input = {
      name: values.name.trim(),
      companyId: values.companyId,
      primaryContactId: emptyToNull(values.primaryContactId),
      ownerId: emptyToNull(values.ownerId),
      amount: Number(values.amount),
      currency: deal?.deal.currency ?? null,
      closeDate: emptyToNull(values.closeDate),
      description: emptyToNull(values.description),
      stage: deal ? null : (values.stage as DealStage),
    }
    try {
      const saved = deal ? await updateDeal(deal.deal.id, input) : await createDeal(input)
      await invalidateApi(queryClient, '/api/deals', '/api/companies', '/api/contacts', '/api/crm', '/api/activities', '/api/search')
      toast.success(deal ? 'Deal updated' : 'Deal created')
      onOpenChange(false)
      onSaved?.(saved)
    } catch (error) {
      if (!applyFieldErrors(error, setError, FIELDS)) toast.error(problemMessage(error))
    }
  })

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title={deal ? 'Edit deal' : 'New deal'} className="max-w-xl">
        <form onSubmit={onSubmit} noValidate className="grid gap-4 sm:grid-cols-2">
          <Field label="Deal name" htmlFor="deal-name" error={errors.name?.message} className="sm:col-span-2">
            <Input {...fieldAria('deal-name', errors.name?.message)} autoFocus {...register('name')} />
          </Field>
          <Field label="Company" htmlFor="deal-company" error={errors.companyId?.message}>
            <CompanySelect
              {...fieldAria('deal-company', errors.companyId?.message)}
              {...companyField}
              onChange={(e) => {
                void companyField.onChange(e)
                setValue('primaryContactId', '')
              }}
            />
          </Field>
          <Field label="Primary contact" htmlFor="deal-contact" error={errors.primaryContactId?.message}>
            <ContactSelect {...fieldAria('deal-contact', errors.primaryContactId?.message)} companyId={companyId} {...register('primaryContactId')} />
          </Field>
          <Field label="Amount" htmlFor="deal-amount" error={errors.amount?.message} hint={deal ? `Currency: ${deal.deal.currency}` : 'Workspace currency'}>
            <Input {...fieldAria('deal-amount', errors.amount?.message)} inputMode="decimal" {...register('amount')} />
          </Field>
          <Field label="Expected close" htmlFor="deal-close" error={errors.closeDate?.message}>
            <Input {...fieldAria('deal-close', errors.closeDate?.message)} type="date" {...register('closeDate')} />
          </Field>
          {!deal && (
            <Field label="Stage" htmlFor="deal-stage" error={errors.stage?.message}>
              <Select {...fieldAria('deal-stage', errors.stage?.message)} {...register('stage')}>
                {STAGES.filter((s) => !s.closed).map((s) => (
                  <option key={s.stage} value={s.stage}>
                    {s.label}
                  </option>
                ))}
              </Select>
            </Field>
          )}
          <Field label="Owner" htmlFor="deal-owner" error={errors.ownerId?.message}>
            <OwnerSelect {...fieldAria('deal-owner', errors.ownerId?.message)} placeholder={deal ? 'Unassigned' : 'Me'} {...register('ownerId')} />
          </Field>
          <Field label="Description" htmlFor="deal-description" error={errors.description?.message} className="sm:col-span-2">
            <Textarea {...fieldAria('deal-description', errors.description?.message)} rows={3} {...register('description')} />
          </Field>
          <DialogFooter className="sm:col-span-2">
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              Cancel
            </Button>
            <Button type="submit" loading={isSubmitting}>
              {deal ? 'Save changes' : 'Create deal'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
