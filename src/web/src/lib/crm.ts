import { CalendarClock, CheckSquare, GitCommitHorizontal, Mail, MessageSquareText, Phone, Sparkles, Users, Zap, type LucideIcon } from 'lucide-react'
import type { ActivityKind, DealStage } from '@/api/generated/model'

export interface StageMeta {
  stage: DealStage
  label: string
  probability: number
  /** Tailwind classes for the stage dot/accent. */
  dot: string
  closed: boolean
}

export const STAGES: StageMeta[] = [
  { stage: 'Qualification', label: 'Qualification', probability: 10, dot: 'bg-slate-400', closed: false },
  { stage: 'Discovery', label: 'Discovery', probability: 25, dot: 'bg-sky-500', closed: false },
  { stage: 'Proposal', label: 'Proposal', probability: 50, dot: 'bg-violet-500', closed: false },
  { stage: 'Negotiation', label: 'Negotiation', probability: 75, dot: 'bg-amber-500', closed: false },
  { stage: 'ClosedWon', label: 'Closed won', probability: 100, dot: 'bg-emerald-500', closed: true },
  { stage: 'ClosedLost', label: 'Closed lost', probability: 0, dot: 'bg-rose-500', closed: true },
]

export const stageMeta = (stage: DealStage) => STAGES.find((s) => s.stage === stage) ?? STAGES[0]

export interface ActivityMeta {
  label: string
  icon: LucideIcon
  tone: string
}

export const ACTIVITY_META: Record<ActivityKind, ActivityMeta> = {
  Note: { label: 'Note', icon: MessageSquareText, tone: 'bg-secondary text-secondary-foreground' },
  Call: { label: 'Call', icon: Phone, tone: 'bg-sky-500/15 text-sky-700 dark:text-sky-300' },
  Email: { label: 'Email', icon: Mail, tone: 'bg-violet-500/15 text-violet-700 dark:text-violet-300' },
  Meeting: { label: 'Meeting', icon: Users, tone: 'bg-amber-500/15 text-amber-800 dark:text-amber-300' },
  Task: { label: 'Task', icon: CheckSquare, tone: 'bg-emerald-500/15 text-emerald-700 dark:text-emerald-300' },
  StageChange: { label: 'Stage change', icon: GitCommitHorizontal, tone: 'bg-muted text-muted-foreground' },
  System: { label: 'System', icon: Zap, tone: 'bg-muted text-muted-foreground' },
  AiAction: { label: 'AI action', icon: Sparkles, tone: 'bg-accent/20 text-accent-foreground dark:text-accent' },
}

export const LOGGABLE_KINDS: ActivityKind[] = ['Note', 'Call', 'Email', 'Meeting', 'Task']

export const DueIcon = CalendarClock
