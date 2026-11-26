import { cn } from '@/lib/utils'

/** OpenRevenue mark: three ascending bars (quote → bill → collect). */
export function LogoMark({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 32 32" className={cn('size-8', className)} aria-hidden>
      <rect width="32" height="32" rx="8" fill="#0F766E" />
      <rect x="7" y="17" width="4" height="8" rx="1.5" fill="#CCFBF1" />
      <rect x="14" y="12" width="4" height="13" rx="1.5" fill="#99F6E4" />
      <rect x="21" y="7" width="4" height="18" rx="1.5" fill="#FBBF24" />
    </svg>
  )
}

export function Logo({ className, inverted = false }: { className?: string; inverted?: boolean }) {
  return (
    <span className={cn('inline-flex items-center gap-2', className)}>
      <LogoMark />
      <span className={cn('text-lg font-semibold tracking-tight', inverted ? 'text-sidebar-foreground' : 'text-foreground')}>
        Open<span className="text-primary">Revenue</span>
      </span>
    </span>
  )
}
