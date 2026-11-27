import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Pencil, Plus, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import {
  getGetPriceBookQueryKey,
  removePriceBookEntry,
  upsertPriceBookEntry,
  useGetPriceBook,
  useListPriceBooks,
  useListProducts,
} from '@/api/generated/endpoints/catalog/catalog'
import type { PriceBookEntryDto, PricingModel, PriceTierDto } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Select } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { cadence, PRICING_MODEL_HELP, PRICING_MODEL_LABEL } from '@/lib/cpq'
import { formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'

export function PriceBooksTab({ canManage }: { canManage: boolean }) {
  const books = useListPriceBooks()
  const [selected, setSelected] = useState<string | null>(null)
  const bookId = selected ?? books.data?.[0]?.id ?? null

  if (books.isPending) return <Skeleton className="h-80 w-full" />
  if (books.isError) return <ErrorState message="Could not load price books." onRetry={() => void books.refetch()} />

  return (
    <div className="grid gap-5 lg:grid-cols-[16rem_minmax(0,1fr)]">
      <nav aria-label="Price books" className="space-y-1.5">
        {books.data.map((b) => (
          <button
            key={b.id}
            type="button"
            onClick={() => setSelected(b.id)}
            aria-current={b.id === bookId ? 'true' : undefined}
            className={cn('w-full rounded-lg border p-3 text-left text-sm transition-colors hover:bg-muted', b.id === bookId && 'border-primary bg-secondary/50')}
          >
            <span className="flex items-center justify-between gap-2">
              <span className="font-medium">{b.name}</span>
              {b.isDefault && <Badge tone="primary">Default</Badge>}
            </span>
            <span className="mt-0.5 block text-xs text-muted-foreground">
              {b.currency} · {b.entryCount} products{b.isActive ? '' : ' · inactive'}
            </span>
          </button>
        ))}
      </nav>
      {bookId && <PriceBookEntries key={bookId} bookId={bookId} canManage={canManage} />}
    </div>
  )
}

function PriceBookEntries({ bookId, canManage }: { bookId: string; canManage: boolean }) {
  const queryClient = useQueryClient()
  const book = useGetPriceBook(bookId)
  const products = useListProducts({ includeInactive: false }, { query: { enabled: canManage } })
  const [editing, setEditing] = useState<{ productId: string; name: string; entry?: PriceBookEntryDto } | null>(null)

  if (book.isPending) return <Skeleton className="h-80 w-full" />
  if (book.isError) return <ErrorState message="Could not load this price book." onRetry={() => void book.refetch()} />

  const currency = book.data.priceBook.currency
  const priced = new Set(book.data.entries.map((e) => e.productId))
  const unpriced = products.data?.filter((p) => !priced.has(p.id)) ?? []

  const remove = async (entry: PriceBookEntryDto) => {
    try {
      queryClient.setQueryData(getGetPriceBookQueryKey(bookId), await removePriceBookEntry(bookId, entry.productId))
      await invalidateApi(queryClient, '/api/price-books')
      toast.success(`${entry.productName} removed from ${book.data.priceBook.name}`)
    } catch (error) {
      toast.error(problemMessage(error))
    }
  }

  return (
    <Card className="overflow-hidden">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b p-4">
        <div>
          <h2 className="font-semibold">{book.data.priceBook.name}</h2>
          {book.data.priceBook.description && <p className="text-sm text-muted-foreground">{book.data.priceBook.description}</p>}
        </div>
        {canManage && unpriced.length > 0 && (
          <Select
            aria-label="Add a product to this price book"
            value=""
            className="w-64"
            onChange={(e) => {
              const product = unpriced.find((p) => p.id === e.target.value)
              if (product) setEditing({ productId: product.id, name: product.name })
            }}
          >
            <option value="">Add a product…</option>
            {unpriced.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </Select>
        )}
      </div>
      {book.data.entries.length === 0 ? (
        <div className="p-6">
          <EmptyState title="No prices yet" description="Add products to make them available on quotes using this price book." />
        </div>
      ) : (
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
              <tr>
                <th scope="col" className="px-4 py-2.5 font-medium">Product</th>
                <th scope="col" className="px-4 py-2.5 font-medium">Pricing</th>
                <th scope="col" className="px-4 py-2.5 text-right font-medium">Price</th>
                {canManage && <th scope="col" className="w-24" aria-label="Actions" />}
              </tr>
            </thead>
            <tbody className="divide-y">
              {book.data.entries.map((e) => (
                <tr key={e.id} className="align-top">
                  <td className="px-4 py-3">
                    <p className="font-medium">{e.productName}</p>
                    <p className="text-xs text-muted-foreground">
                      {e.sku} · {cadence(e.productType, e.billingPeriod)} · per {e.unit}
                    </p>
                  </td>
                  <td className="px-4 py-3">
                    <Badge tone={e.pricingModel === 'Flat' ? 'neutral' : 'primary'}>{PRICING_MODEL_LABEL[e.pricingModel]}</Badge>
                  </td>
                  <td className="px-4 py-3 text-right tabular-nums">
                    {e.pricingModel === 'Flat' ? (
                      formatMoney(e.unitPrice, currency, { maximumFractionDigits: 2 })
                    ) : (
                      <ul className="space-y-0.5 text-xs">
                        {e.tiers.map((t) => (
                          <li key={t.fromQuantity}>
                            <span className="text-muted-foreground">
                              {t.fromQuantity}
                              {t.upTo ? `–${t.upTo}` : '+'}:
                            </span>{' '}
                            {formatMoney(t.unitPrice, currency, { maximumFractionDigits: 2 })}
                          </li>
                        ))}
                      </ul>
                    )}
                  </td>
                  {canManage && (
                    <td className="px-2 py-2 text-right">
                      <Button variant="ghost" size="icon" className="size-8" onClick={() => setEditing({ productId: e.productId, name: e.productName, entry: e })} aria-label={`Edit price for ${e.productName}`}>
                        <Pencil aria-hidden />
                      </Button>
                      <Button variant="ghost" size="icon" className="size-8" onClick={() => void remove(e)} aria-label={`Remove ${e.productName}`}>
                        <Trash2 aria-hidden />
                      </Button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <EntryDialog bookId={bookId} currency={currency} editing={editing} onClose={() => setEditing(null)} />
    </Card>
  )
}

function EntryDialog({
  bookId,
  currency,
  editing,
  onClose,
}: {
  bookId: string
  currency: string
  editing: { productId: string; name: string; entry?: PriceBookEntryDto } | null
  onClose: () => void
}) {
  return (
    <Dialog open={editing !== null} onOpenChange={(o) => !o && onClose()}>
      {editing && (
        <DialogContent title={`Price for ${editing.name}`} description={`Per unit, per billing period, in ${currency}.`}>
          <EntryForm bookId={bookId} editing={editing} onClose={onClose} />
        </DialogContent>
      )}
    </Dialog>
  )
}

function EntryForm({ bookId, editing, onClose }: { bookId: string; editing: { productId: string; entry?: PriceBookEntryDto }; onClose: () => void }) {
  const queryClient = useQueryClient()
  const [model, setModel] = useState<PricingModel>(editing.entry?.pricingModel ?? 'Flat')
  const [unitPrice, setUnitPrice] = useState(String(editing.entry?.unitPrice ?? ''))
  const [tiers, setTiers] = useState<{ from: string; upTo: string; price: string }[]>(
    editing.entry?.tiers.length
      ? editing.entry.tiers.map((t) => ({ from: String(t.fromQuantity), upTo: t.upTo ? String(t.upTo) : '', price: String(t.unitPrice) }))
      : [{ from: '1', upTo: '', price: '' }],
  )
  const [saving, setSaving] = useState(false)

  const setTier = (i: number, patch: Partial<(typeof tiers)[number]>) => setTiers((all) => all.map((t, idx) => (idx === i ? { ...t, ...patch } : t)))
  const addTier = () =>
    setTiers((all) => {
      const last = all.at(-1)
      const nextFrom = last?.upTo ? String(Number(last.upTo) + 1) : ''
      return [...all, { from: nextFrom, upTo: '', price: '' }]
    })

  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    setSaving(true)
    try {
      const payloadTiers: PriceTierDto[] | null =
        model === 'Flat' ? null : tiers.map((t) => ({ fromQuantity: Number(t.from), upTo: t.upTo ? Number(t.upTo) : null, unitPrice: Number(t.price) }))
      const result = await upsertPriceBookEntry(bookId, editing.productId, { pricingModel: model, unitPrice: Number(unitPrice || 0), tiers: payloadTiers })
      queryClient.setQueryData(getGetPriceBookQueryKey(bookId), result)
      await invalidateApi(queryClient, '/api/price-books')
      toast.success('Price saved')
      onClose()
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setSaving(false)
    }
  }

  return (
    <form onSubmit={save} className="space-y-4">
      <Field label="Pricing model" htmlFor="entry-model" hint={PRICING_MODEL_HELP[model]}>
        <Select id="entry-model" value={model} onChange={(e) => setModel(e.target.value as PricingModel)}>
          {(['Flat', 'Volume', 'Graduated'] as const).map((m) => (
            <option key={m} value={m}>
              {PRICING_MODEL_LABEL[m]}
            </option>
          ))}
        </Select>
      </Field>
      {model === 'Flat' ? (
        <Field label="Unit price" htmlFor="entry-price">
          <Input id="entry-price" inputMode="decimal" value={unitPrice} onChange={(e) => setUnitPrice(e.target.value.replace(/[^\d.]/g, ''))} required />
        </Field>
      ) : (
        <fieldset className="space-y-2">
          <legend className="text-sm font-medium">Tiers</legend>
          <div className="grid grid-cols-[1fr_1fr_1fr_auto] gap-2 text-xs text-muted-foreground">
            <span>From qty</span>
            <span>Up to (blank = no limit)</span>
            <span>Unit price</span>
            <span className="sr-only">Remove</span>
          </div>
          {tiers.map((t, i) => (
            <div key={i} className="grid grid-cols-[1fr_1fr_1fr_auto] gap-2">
              <Input aria-label={`Tier ${i + 1} from quantity`} inputMode="numeric" value={t.from} onChange={(e) => setTier(i, { from: e.target.value.replace(/\D/g, '') })} />
              <Input aria-label={`Tier ${i + 1} up to quantity`} inputMode="numeric" value={t.upTo} onChange={(e) => setTier(i, { upTo: e.target.value.replace(/\D/g, '') })} />
              <Input aria-label={`Tier ${i + 1} unit price`} inputMode="decimal" value={t.price} onChange={(e) => setTier(i, { price: e.target.value.replace(/[^\d.]/g, '') })} />
              <Button type="button" variant="ghost" size="icon" onClick={() => setTiers((all) => all.filter((_, idx) => idx !== i))} disabled={tiers.length === 1} aria-label={`Remove tier ${i + 1}`}>
                <Trash2 aria-hidden />
              </Button>
            </div>
          ))}
          <Button type="button" variant="outline" size="sm" onClick={addTier}>
            <Plus aria-hidden /> Add tier
          </Button>
          <p className="text-xs text-muted-foreground">Tiers must start at 1 and be contiguous; only the last tier can be open-ended.</p>
        </fieldset>
      )}
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onClose}>
          Cancel
        </Button>
        <Button type="submit" loading={saving}>
          Save price
        </Button>
      </DialogFooter>
    </form>
  )
}
