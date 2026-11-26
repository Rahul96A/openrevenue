import { useEffect } from 'react'
import { useForm } from 'react-hook-form'
import { zodResolver } from '@hookform/resolvers/zod'
import { z } from 'zod'
import { useQueryClient } from '@tanstack/react-query'
import { toast } from 'sonner'
import { createContact, updateContact } from '@/api/generated/endpoints/contacts/contacts'
import type { ContactDetailDto, ContactSummaryDto } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field } from '@/components/ui/form'
import { fieldAria } from '@/lib/hooks'
import { Input } from '@/components/ui/primitives'
import { applyFieldErrors, emptyToNull, invalidateApi, problemMessage } from '@/lib/api-helpers'
import { CompanySelect, OwnerSelect } from './pickers'

const schema = z.object({
  firstName: z.string().trim().min(1, 'First name is required').max(100),
  lastName: z.string().trim().min(1, 'Last name is required').max(100),
  email: z.union([z.literal(''), z.email('Enter a valid email')]),
  phone: z.string().max(50),
  jobTitle: z.string().max(150),
  companyId: z.string(),
  ownerId: z.string(),
})
type FormValues = z.infer<typeof schema>
const FIELDS = Object.keys(schema.shape)

function toForm(contact?: ContactSummaryDto, defaultCompanyId?: string): FormValues {
  return {
    firstName: contact?.firstName ?? '',
    lastName: contact?.lastName ?? '',
    email: contact?.email ?? '',
    phone: contact?.phone ?? '',
    jobTitle: contact?.jobTitle ?? '',
    companyId: contact?.companyId ?? defaultCompanyId ?? '',
    ownerId: contact?.ownerId ?? '',
  }
}

export function ContactFormDialog({
  open,
  onOpenChange,
  contact,
  defaultCompanyId,
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  contact?: ContactSummaryDto
  defaultCompanyId?: string
  onSaved?: (contact: ContactDetailDto) => void
}) {
  const queryClient = useQueryClient()
  const {
    register,
    handleSubmit,
    reset,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: toForm(contact, defaultCompanyId) })

  useEffect(() => {
    if (open) reset(toForm(contact, defaultCompanyId))
  }, [open, contact, defaultCompanyId, reset])

  const onSubmit = handleSubmit(async (values) => {
    const input = {
      firstName: values.firstName.trim(),
      lastName: values.lastName.trim(),
      email: emptyToNull(values.email),
      phone: emptyToNull(values.phone),
      jobTitle: emptyToNull(values.jobTitle),
      companyId: emptyToNull(values.companyId),
      ownerId: emptyToNull(values.ownerId),
    }
    try {
      const saved = contact ? await updateContact(contact.id, input) : await createContact(input)
      await invalidateApi(queryClient, '/api/contacts', '/api/companies', '/api/search')
      toast.success(contact ? 'Contact updated' : `${saved.contact.fullName} added`)
      onOpenChange(false)
      onSaved?.(saved)
    } catch (error) {
      if (!applyFieldErrors(error, setError, FIELDS)) toast.error(problemMessage(error))
    }
  })

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title={contact ? 'Edit contact' : 'New contact'}>
        <form onSubmit={onSubmit} noValidate className="grid gap-4 sm:grid-cols-2">
          <Field label="First name" htmlFor="contact-first" error={errors.firstName?.message}>
            <Input {...fieldAria('contact-first', errors.firstName?.message)} autoFocus autoComplete="off" {...register('firstName')} />
          </Field>
          <Field label="Last name" htmlFor="contact-last" error={errors.lastName?.message}>
            <Input {...fieldAria('contact-last', errors.lastName?.message)} autoComplete="off" {...register('lastName')} />
          </Field>
          <Field label="Email" htmlFor="contact-email" error={errors.email?.message} className="sm:col-span-2">
            <Input {...fieldAria('contact-email', errors.email?.message)} type="email" autoComplete="off" {...register('email')} />
          </Field>
          <Field label="Job title" htmlFor="contact-title" error={errors.jobTitle?.message}>
            <Input {...fieldAria('contact-title', errors.jobTitle?.message)} {...register('jobTitle')} />
          </Field>
          <Field label="Phone" htmlFor="contact-phone" error={errors.phone?.message}>
            <Input {...fieldAria('contact-phone', errors.phone?.message)} type="tel" {...register('phone')} />
          </Field>
          <Field label="Company" htmlFor="contact-company" error={errors.companyId?.message}>
            <CompanySelect {...fieldAria('contact-company', errors.companyId?.message)} placeholder="No company" {...register('companyId')} />
          </Field>
          <Field label="Owner" htmlFor="contact-owner" error={errors.ownerId?.message}>
            <OwnerSelect {...fieldAria('contact-owner', errors.ownerId?.message)} placeholder={contact ? 'Unassigned' : 'Me'} {...register('ownerId')} />
          </Field>
          <DialogFooter className="sm:col-span-2">
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              Cancel
            </Button>
            <Button type="submit" loading={isSubmitting}>
              {contact ? 'Save changes' : 'Add contact'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
