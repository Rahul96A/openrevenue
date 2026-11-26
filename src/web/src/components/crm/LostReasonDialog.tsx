import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select, Textarea } from '@/components/ui/form'

const COMMON_REASONS = ['Chose a competitor', 'Budget frozen', 'No decision', 'Missing feature or integration', 'Timing — revisit later']

/** Asks for a lost reason before moving a deal to Closed lost. */
export function LostReasonDialog({
  open,
  dealName,
  onCancel,
  onConfirm,
}: {
  open: boolean
  dealName?: string
  onCancel: () => void
  onConfirm: (reason: string) => void
}) {
  return (
    <Dialog open={open} onOpenChange={(o) => !o && onCancel()}>
      <DialogContent title="Mark deal as lost" description={dealName ? `Why was “${dealName}” lost?` : 'Why was this deal lost?'}>
        {/* Radix unmounts the content when closed, so the form state starts fresh on every open. */}
        <LostReasonForm onCancel={onCancel} onConfirm={onConfirm} />
      </DialogContent>
    </Dialog>
  )
}

function LostReasonForm({ onCancel, onConfirm }: { onCancel: () => void; onConfirm: (reason: string) => void }) {
  const [preset, setPreset] = useState(COMMON_REASONS[0])
  const [detail, setDetail] = useState('')

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        onConfirm(detail.trim() ? `${preset}: ${detail.trim()}` : preset)
      }}
      className="space-y-4"
    >
      <Field label="Reason" htmlFor="lost-reason">
        <Select id="lost-reason" value={preset} onChange={(e) => setPreset(e.target.value)}>
          {COMMON_REASONS.map((r) => (
            <option key={r}>{r}</option>
          ))}
        </Select>
      </Field>
      <Field label="Details (optional)" htmlFor="lost-detail">
        <Textarea id="lost-detail" rows={2} maxLength={400} value={detail} onChange={(e) => setDetail(e.target.value)} />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onCancel}>
          Cancel
        </Button>
        <Button type="submit" variant="destructive">
          Mark as lost
        </Button>
      </DialogFooter>
    </form>
  )
}
