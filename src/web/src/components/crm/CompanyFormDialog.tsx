import { useEffect } from 'react'
import { useForm } from 'react-hook-form'
import { zodResolver } from '@hookform/resolvers/zod'
import { z } from 'zod'
import { useQueryClient } from '@tanstack/react-query'
import { toast } from 'sonner'
import { createCompany, updateCompany } from '@/api/generated/endpoints/companies/companies'
import type { CompanyDetailDto } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Textarea } from '@/components/ui/form'
import { fieldAria } from '@/lib/hooks'
import { Input } from '@/components/ui/primitives'
import { applyFieldErrors, emptyToNull, invalidateApi, numberOrNull, problemMessage } from '@/lib/api-helpers'
import { OwnerSelect } from './pickers'

const schema = z.object({
  name: z.string().trim().min(1, 'Company name is required').max(200),
  domain: z
    .string()
    .trim()
    .max(253)
    .refine((v) => v === '' || /^(?!-)[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$/.test(v), 'Enter a domain like example.com'),
  industry: z.string().max(100),
  employeeCount: z.string().refine((v) => v === '' || (/^\d+$/.test(v) && Number(v) < 10_000_000), 'Enter a whole number'),
  website: z.string().trim().refine((v) => v === '' || /^https?:\/\/\S+$/i.test(v), 'Start with https://'),
  phone: z.string().max(50),
  city: z.string().max(100),
  country: z.string().trim().refine((v) => v === '' || /^[A-Za-z]{2}$/.test(v), 'Two-letter code, e.g. US'),
  ownerId: z.string(),
  description: z.string().max(4000),
})
type FormValues = z.infer<typeof schema>
const FIELDS = Object.keys(schema.shape)

function toForm(company?: CompanyDetailDto): FormValues {
  return {
    name: company?.name ?? '',
    domain: company?.domain ?? '',
    industry: company?.industry ?? '',
    employeeCount: company?.employeeCount?.toString() ?? '',
    website: company?.website ?? '',
    phone: company?.phone ?? '',
    city: company?.city ?? '',
    country: company?.country ?? '',
    ownerId: company?.ownerId ?? '',
    description: company?.description ?? '',
  }
}

export function CompanyFormDialog({
  open,
  onOpenChange,
  company,
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  company?: CompanyDetailDto
  onSaved?: (company: CompanyDetailDto) => void
}) {
  const queryClient = useQueryClient()
  const {
    register,
    handleSubmit,
    reset,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: toForm(company) })

  useEffect(() => {
    if (open) reset(toForm(company))
  }, [open, company, reset])

  const onSubmit = handleSubmit(async (values) => {
    const input = {
      name: values.name.trim(),
      domain: emptyToNull(values.domain),
      industry: emptyToNull(values.industry),
      employeeCount: numberOrNull(values.employeeCount),
      annualRevenue: company?.annualRevenue ?? null,
      phone: emptyToNull(values.phone),
      website: emptyToNull(values.website),
      city: emptyToNull(values.city),
      region: company?.region ?? null,
      country: emptyToNull(values.country)?.toUpperCase() ?? null,
      description: emptyToNull(values.description),
      ownerId: emptyToNull(values.ownerId),
    }
    try {
      const saved = company ? await updateCompany(company.id, input) : await createCompany(input)
      await invalidateApi(queryClient, '/api/companies', '/api/search')
      toast.success(company ? 'Company updated' : `${saved.name} created`)
      onOpenChange(false)
      onSaved?.(saved)
    } catch (error) {
      if (!applyFieldErrors(error, setError, FIELDS)) toast.error(problemMessage(error))
    }
  })

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title={company ? 'Edit company' : 'New company'} className="max-w-2xl">
        <form onSubmit={onSubmit} noValidate className="grid gap-4 sm:grid-cols-2">
          <Field label="Company name" htmlFor="company-name" error={errors.name?.message} className="sm:col-span-2">
            <Input {...fieldAria('company-name', errors.name?.message)} autoFocus {...register('name')} />
          </Field>
          <Field label="Domain" htmlFor="company-domain" error={errors.domain?.message}>
            <Input {...fieldAria('company-domain', errors.domain?.message)} placeholder="example.com" {...register('domain')} />
          </Field>
          <Field label="Industry" htmlFor="company-industry" error={errors.industry?.message}>
            <Input {...fieldAria('company-industry', errors.industry?.message)} {...register('industry')} />
          </Field>
          <Field label="Website" htmlFor="company-website" error={errors.website?.message}>
            <Input {...fieldAria('company-website', errors.website?.message)} placeholder="https://" {...register('website')} />
          </Field>
          <Field label="Phone" htmlFor="company-phone" error={errors.phone?.message}>
            <Input {...fieldAria('company-phone', errors.phone?.message)} type="tel" {...register('phone')} />
          </Field>
          <Field label="City" htmlFor="company-city" error={errors.city?.message}>
            <Input {...fieldAria('company-city', errors.city?.message)} {...register('city')} />
          </Field>
          <Field label="Country" htmlFor="company-country" error={errors.country?.message} hint="ISO code, e.g. US, GB, DE">
            <Input {...fieldAria('company-country', errors.country?.message)} maxLength={2} className="uppercase" {...register('country')} />
          </Field>
          <Field label="Employees" htmlFor="company-employees" error={errors.employeeCount?.message}>
            <Input {...fieldAria('company-employees', errors.employeeCount?.message)} inputMode="numeric" {...register('employeeCount')} />
          </Field>
          <Field label="Owner" htmlFor="company-owner" error={errors.ownerId?.message}>
            <OwnerSelect {...fieldAria('company-owner', errors.ownerId?.message)} placeholder={company ? 'Unassigned' : 'Me'} {...register('ownerId')} />
          </Field>
          <Field label="Description" htmlFor="company-description" error={errors.description?.message} className="sm:col-span-2">
            <Textarea {...fieldAria('company-description', errors.description?.message)} rows={3} {...register('description')} />
          </Field>
          <DialogFooter className="sm:col-span-2">
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              Cancel
            </Button>
            <Button type="submit" loading={isSubmitting}>
              {company ? 'Save changes' : 'Create company'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
