/** Report filters (URL search state) and chart series roles shared by the reports screens. */

/** Series roles map to validated palette slots (see index.css); text never uses these colors. */
export const SERIES = {
  quoted: { label: 'Quoted', color: 'var(--series-1)' },
  billed: { label: 'Billed', color: 'var(--series-2)' },
  collected: { label: 'Collected', color: 'var(--series-3)' },
} as const

export type RangePreset = 'month' | '3m' | '6m' | '12m' | 'ytd' | 'last-year' | 'custom'

export interface ReportsSearch {
  range?: RangePreset
  from?: string
  to?: string
  owner?: string
  product?: string
}

export const RANGE_PRESETS: { value: RangePreset; label: string }[] = [
  { value: 'month', label: 'This month' },
  { value: '3m', label: 'Last 3 months' },
  { value: '6m', label: 'Last 6 months' },
  { value: '12m', label: 'Last 12 months' },
  { value: 'ytd', label: 'Year to date' },
  { value: 'last-year', label: 'Last year' },
  { value: 'custom', label: 'Custom range' },
]

const iso = (d: Date) => d.toLocaleDateString('en-CA')

/** Calendar-month presets ending today (local dates); custom uses the from/to search params. */
export function resolveRange(search: ReportsSearch): { from: string; to: string } {
  const today = new Date()
  const monthsBack = (n: number) => iso(new Date(today.getFullYear(), today.getMonth() - (n - 1), 1))
  switch (search.range ?? '12m') {
    case 'month':
      return { from: monthsBack(1), to: iso(today) }
    case '3m':
      return { from: monthsBack(3), to: iso(today) }
    case '6m':
      return { from: monthsBack(6), to: iso(today) }
    case 'ytd':
      return { from: iso(new Date(today.getFullYear(), 0, 1)), to: iso(today) }
    case 'last-year':
      return { from: iso(new Date(today.getFullYear() - 1, 0, 1)), to: iso(new Date(today.getFullYear() - 1, 11, 31)) }
    case 'custom':
      return { from: search.from ?? monthsBack(12), to: search.to ?? iso(today) }
    default:
      return { from: monthsBack(12), to: iso(today) }
  }
}


/** Round axis ticks (0 and multiples of 1, 2, 2.5 or 5 × 10^n) covering `max`, about `count` intervals. */
export function niceTicks(max: number, count = 4): number[] {
  if (!(max > 0)) return [0, 1]
  const raw = max / count
  const magnitude = 10 ** Math.floor(Math.log10(raw))
  const step = [1, 2, 2.5, 5, 10].map((m) => m * magnitude).find((s) => s >= raw) ?? 10 * magnitude
  const ticks: number[] = []
  for (let t = 0; t < max + step; t += step) ticks.push(Math.round(t * 100) / 100)
  return ticks
}
