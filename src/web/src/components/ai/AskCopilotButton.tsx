import { Sparkles } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { useAssistant } from './AssistantPanel'

/** Opens Quote Copilot with the current deal as context. */
export function AskCopilotButton({ dealId, dealName }: { dealId: string; dealName: string }) {
  const { show } = useAssistant()
  return (
    <Button variant="outline" onClick={() => show('quote-copilot', { id: dealId, name: dealName })}>
      <Sparkles aria-hidden /> Ask Copilot
    </Button>
  )
}
