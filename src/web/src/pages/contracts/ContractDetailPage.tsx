import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Ban, Download, Fingerprint, Pencil } from 'lucide-react'
import { toast } from 'sonner'
import { getGetContractQueryKey, terminateContract, updateContract, useGetContract } from '@/api/generated/endpoints/contracts/contracts'
import type { ContractDetailDto, RenewalType } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select, Textarea } from '@/components/ui/form'
import { Badge, Card, CardContent, CardHeader, CardTitle, ErrorState, Input } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { CONTRACT_STATUS_META, contractNumber, quoteLabel, RENEWAL_LABEL, renewalTone } from '@/lib/cpq'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { DetailSkeleton, Row, Stat } from '@/pages/crm/CompanyDetailPage'

export function ContractDetailPage({ contractId }: { contractId: string }) {
  const queryClient = useQueryClient()
  const query = useGetContract(contractId)
  const [editing, setEditing] = useState(false)
  const [terminating, setTerminating] = useState(false)
  const [downloading, setDownloading] = useState(false)

  if (query.isError && query.error instanceof ApiError && query.error.status === 404) return <NotFoundPage />
  if (query.isError) return <ErrorState message="Could not load this contract." onRetry={() => void query.refetch()} />
  if (query.isPending) return <DetailSkeleton />

  const c = query.data
  const s = c.summary
  const apply = async (result: ContractDetailDto, message: string) => {
    queryClient.setQueryData(getGetContractQueryKey(contractId), result)
    await invalidateApi(queryClient, '/api/contracts', '/api/activities')
    toast.success(message)
  }

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <Link to="/contracts" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeft className="size-4" aria-hidden /> Contracts
      </Link>

      <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
            <span className="font-mono">{contractNumber(s.number)}</span>
            <Badge tone={CONTRACT_STATUS_META[s.status].tone}>{CONTRACT_STATUS_META[s.status].label}</Badge>
            {s.status === 'Active' && <Badge tone={renewalTone(s.daysUntilEnd)}>{s.daysUntilEnd} days until renewal</Badge>}
          </div>
          <h1 className="mt-1 text-2xl font-semibold tracking-tight">{s.title}</h1>
          <p className="mt-1 text-sm text-muted-foreground">
            <Link to="/companies/$companyId" params={{ companyId: s.companyId }} className="text-primary hover:underline">
              {s.companyName}
            </Link>
            {' · '}
            <Link to="/deals/$dealId" params={{ dealId: s.dealId }} className="text-primary hover:underline">
              Deal
            </Link>
            {c.quoteId && c.quoteNumber && (
              <>
                {' · '}
                <Link to="/quotes/$quoteId" params={{ quoteId: c.quoteId }} className="text-primary hover:underline">
                  {quoteLabel(c.quoteNumber, c.quoteVersion ?? 1)}
                </Link>
              </>
            )}
            {' · '}Owner {s.ownerName ?? 'Unassigned'}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          {s.hasSignature && (
            <Button
              variant="outline"
              loading={downloading}
              onClick={async () => {
                setDownloading(true)
                try {
                  await apiDownload(`/api/contracts/${contractId}/signed-pdf`, `${contractNumber(s.number)}-signed.pdf`)
                } catch (error) {
                  toast.error(problemMessage(error))
                } finally {
                  setDownloading(false)
                }
              }}
            >
              <Download aria-hidden /> Signed PDF
            </Button>
          )}
          {c.actions.canEdit && (
            <Button variant="outline" onClick={() => setEditing(true)}>
              <Pencil aria-hidden /> Renewal settings
            </Button>
          )}
          {c.actions.canTerminate && (
            <Button variant="outline" onClick={() => setTerminating(true)}>
              <Ban aria-hidden /> Terminate
            </Button>
          )}
        </div>
      </div>

      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        <Stat label="Annual recurring value" value={formatMoney(s.annualRecurringValue, s.currency)} />
        <Stat label="First-year value" value={formatMoney(c.totalValue, s.currency)} />
        <Stat label="Term" value={`${formatDate(s.startDate, { month: 'short', day: 'numeric', year: 'numeric' })} – ${formatDate(s.endDate, { month: 'short', day: 'numeric', year: 'numeric' })}`} />
        <Stat label="Notice deadline" value={formatDate(s.noticeDeadline)} />
      </dl>

      <div className="grid gap-5 lg:grid-cols-2">
        <Card>
          <CardHeader>
            <CardTitle>Terms & renewal</CardTitle>
          </CardHeader>
          <CardContent className="space-y-3 text-sm">
            <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
              <Row label="Renewal" value={`${RENEWAL_LABEL[s.renewalType]} · ${c.termMonths}-month term`} />
              <Row label="Notice period" value={`${c.noticeDays} days`} />
              <Row label="Customer contact" value={c.contactName ? `${c.contactName}${c.contactEmail ? ` · ${c.contactEmail}` : ''}` : null} />
              <Row label="One-time fees" value={formatMoney(c.oneTimeValue, s.currency)} />
              <Row label="Signed" value={c.signedAt ? formatDateTime(c.signedAt) : null} />
              {c.terminatedAt && <Row label="Terminated" value={`${formatDate(c.terminatedAt)} — ${c.terminationReason}`} />}
            </dl>
            {c.notes && <p className="rounded-md bg-muted/50 p-3 text-sm">{c.notes}</p>}
            {c.terms && <p className="whitespace-pre-line text-xs text-muted-foreground">{c.terms}</p>}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2">
              <Fingerprint className="size-4 text-primary" aria-hidden /> Signature evidence
            </CardTitle>
          </CardHeader>
          <CardContent className="space-y-3 text-sm">
            {c.signature ? (
              <>
                <div className="flex h-24 items-center justify-center rounded-lg border bg-white">
                  {c.signature.drawnImageDataUrl ? (
                    <img src={c.signature.drawnImageDataUrl} alt={`Drawn signature of ${c.signature.signerName}`} className="max-h-20" />
                  ) : (
                    <span className="text-3xl text-blue-900" style={{ fontFamily: '"Segoe Script", "Brush Script MT", cursive' }}>
                      {c.signature.typedName ?? c.signature.signerName}
                    </span>
                  )}
                </div>
                <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
                  <Row label="Signer" value={`${c.signature.signerName} · ${c.signature.signerEmail}`} />
                  <Row label="Method" value={c.signature.method === 'Drawn' ? 'Drawn signature' : 'Typed signature'} />
                  <Row label="Signed at" value={formatDateTime(c.signature.signedAt)} />
                  <Row label="IP address" value={c.signature.ipAddress} />
                </dl>
                <p className="text-xs text-muted-foreground" title={c.signature.userAgent ?? undefined}>
                  Browser: {c.signature.userAgent ?? 'not recorded'}
                </p>
                <div className="space-y-1">
                  <p className="text-xs font-medium">SHA-256 of the accepted document</p>
                  <code className="block break-all rounded bg-muted px-2 py-1 text-[11px]">{c.signature.acceptedPdfSha256}</code>
                </div>
                <p className="text-xs text-muted-foreground">“{c.signature.consentText}”</p>
              </>
            ) : (
              <p className="text-muted-foreground">This contract was recorded without an OpenRevenue e-signature (signed offline or imported).</p>
            )}
          </CardContent>
        </Card>
      </div>

      <Dialog open={editing} onOpenChange={setEditing}>
        {editing && (
          <DialogContent title="Renewal settings">
            <RenewalForm contract={c} onDone={() => setEditing(false)} onSave={async (input) => apply(await updateContract(contractId, input), 'Renewal settings saved')} />
          </DialogContent>
        )}
      </Dialog>
      <Dialog open={terminating} onOpenChange={setTerminating}>
        {terminating && (
          <DialogContent title={`Terminate ${contractNumber(s.number)}?`} description="The contract stops renewing and no further alerts are sent. This can't be undone.">
            <TerminateForm onDone={() => setTerminating(false)} onConfirm={async (reason) => apply(await terminateContract(contractId, { reason }), 'Contract terminated')} />
          </DialogContent>
        )}
      </Dialog>
    </div>
  )
}

function RenewalForm({ contract, onDone, onSave }: { contract: ContractDetailDto; onDone: () => void; onSave: (input: { renewalType: RenewalType; noticeDays: number; notes: string | null }) => Promise<void> }) {
  const [renewalType, setRenewalType] = useState<RenewalType>(contract.summary.renewalType)
  const [noticeDays, setNoticeDays] = useState(String(contract.noticeDays))
  const [notes, setNotes] = useState(contract.notes ?? '')
  const [saving, setSaving] = useState(false)
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave({ renewalType, noticeDays: Number(noticeDays || 0), notes: notes.trim() || null })
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <Field label="Renewal" htmlFor="c-renewal">
        <Select id="c-renewal" value={renewalType} onChange={(e) => setRenewalType(e.target.value as RenewalType)}>
          <option value="AutoRenew">Auto-renews for another term</option>
          <option value="Manual">Manual renewal (new quote needed)</option>
          <option value="None">Ends at the end date</option>
        </Select>
      </Field>
      <Field label="Notice period (days)" htmlFor="c-notice">
        <Input id="c-notice" inputMode="numeric" value={noticeDays} onChange={(e) => setNoticeDays(e.target.value.replace(/\D/g, ''))} />
      </Field>
      <Field label="Notes" htmlFor="c-notes">
        <Textarea id="c-notes" rows={3} maxLength={4000} value={notes} onChange={(e) => setNotes(e.target.value)} />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" loading={saving}>
          Save
        </Button>
      </DialogFooter>
    </form>
  )
}

function TerminateForm({ onDone, onConfirm }: { onDone: () => void; onConfirm: (reason: string) => Promise<void> }) {
  const [reason, setReason] = useState('')
  const [pending, setPending] = useState(false)
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setPending(true)
        try {
          await onConfirm(reason.trim())
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setPending(false)
        }
      }}
    >
      <Field label="Reason" htmlFor="c-reason" hint="Recorded on the contract and the deal timeline.">
        <Textarea id="c-reason" rows={3} maxLength={1000} value={reason} onChange={(e) => setReason(e.target.value)} autoFocus />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" variant="destructive" disabled={reason.trim() === ''} loading={pending}>
          Terminate contract
        </Button>
      </DialogFooter>
    </form>
  )
}
