import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Package, Pencil, Plus, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import {
  createDiscountRule,
  createProduct,
  createQuoteTemplate,
  deleteDiscountRule,
  updateDiscountRule,
  updateProduct,
  updateQuoteTemplate,
  useListDiscountRules,
  useListProducts,
  useListQuoteTemplates,
} from '@/api/generated/endpoints/catalog/catalog'
import type { BillingPeriod, DiscountRuleDto, GuardrailAction, GuardrailMetric, ProductDto, ProductType, QuoteTemplateDto } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { ConfirmDialog, Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, PageHeader, Select, Textarea } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'
import { cadence } from '@/lib/cpq'
import { formatMoney } from '@/lib/format'
import { ROLE_LABELS, ROLES } from '@/lib/roles'
import { cn } from '@/lib/utils'
import { PriceBooksTab } from './PriceBooksTab'
import { TaxRulesTab } from './TaxRulesTab'
import { KnowledgeTab } from './KnowledgeTab'

export type CatalogTab = 'products' | 'price-books' | 'guardrails' | 'templates' | 'tax' | 'knowledge'

const TABS: { id: CatalogTab; label: string }[] = [
  { id: 'products', label: 'Products' },
  { id: 'price-books', label: 'Price books' },
  { id: 'guardrails', label: 'Discount guardrails' },
  { id: 'templates', label: 'Quote templates' },
  { id: 'tax', label: 'Tax rules' },
  { id: 'knowledge', label: 'Knowledge base' },
]

export function CatalogPage({ tab, onTabChange }: { tab: CatalogTab; onTabChange: (tab: CatalogTab) => void }) {
  const { hasRole } = useAuth()
  const canManage = hasRole(ROLES.Admin, ROLES.Finance)
  const isAdmin = hasRole(ROLES.Admin)

  return (
    <div className="mx-auto max-w-7xl space-y-5">
      <PageHeader
        title="Catalog"
        description={canManage ? 'Products, pricing and the guardrails that keep discounts in check.' : 'Products, pricing and discount guardrails (read-only for your role).'}
      />
      <div role="tablist" aria-label="Catalog sections" className="flex gap-1 overflow-x-auto overflow-y-hidden shadow-[inset_0_-1px_0_var(--color-border)]">
        {TABS.map((t) => (
          <button
            key={t.id}
            role="tab"
            type="button"
            aria-selected={tab === t.id}
            onClick={() => onTabChange(t.id)}
            className={cn(
              'whitespace-nowrap border-b-2 px-3 py-2 text-sm font-medium transition-colors',
              tab === t.id ? 'border-primary text-foreground' : 'border-transparent text-muted-foreground hover:text-foreground',
            )}
          >
            {t.label}
          </button>
        ))}
      </div>
      <div role="tabpanel">
        {tab === 'products' && <ProductsTab canManage={canManage} />}
        {tab === 'price-books' && <PriceBooksTab canManage={canManage} />}
        {tab === 'guardrails' && <GuardrailsTab canManage={canManage} />}
        {tab === 'templates' && <TemplatesTab canManage={isAdmin} />}
        {tab === 'tax' && <TaxRulesTab canManage={canManage} />}
        {tab === 'knowledge' && <KnowledgeTab canManage={isAdmin} />}
      </div>
    </div>
  )
}

// ---------------------------------------------------------------- Products

function ProductsTab({ canManage }: { canManage: boolean }) {
  const products = useListProducts({ includeInactive: true })
  const [editing, setEditing] = useState<ProductDto | 'new' | null>(null)

  if (products.isPending) return <Skeleton className="h-80 w-full" />
  if (products.isError) return <ErrorState message="Could not load products." onRetry={() => void products.refetch()} />

  return (
    <div className="space-y-3">
      {canManage && (
        <div className="flex justify-end">
          <Button onClick={() => setEditing('new')}>
            <Plus aria-hidden /> New product
          </Button>
        </div>
      )}
      {products.data.length === 0 ? (
        <EmptyState icon={<Package />} title="No products yet" />
      ) : (
        <Card className="overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="border-b bg-muted/50 text-left text-xs uppercase tracking-wide text-muted-foreground">
                <tr>
                  <th scope="col" className="px-4 py-2.5 font-medium">Product</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Billing</th>
                  <th scope="col" className="hidden px-4 py-2.5 font-medium md:table-cell">Category</th>
                  <th scope="col" className="px-4 py-2.5 font-medium">Status</th>
                  {canManage && <th scope="col" className="w-14" aria-label="Edit" />}
                </tr>
              </thead>
              <tbody className="divide-y">
                {products.data.map((p) => (
                  <tr key={p.id} className={cn(!p.isActive && 'opacity-60')}>
                    <td className="px-4 py-3">
                      <p className="font-medium">{p.name}</p>
                      <p className="text-xs text-muted-foreground">
                        {p.sku}
                        {p.description ? ` · ${p.description}` : ''}
                      </p>
                    </td>
                    <td className="whitespace-nowrap px-4 py-3">
                      {cadence(p.type, p.billingPeriod)} <span className="text-muted-foreground">· per {p.unit}</span>
                    </td>
                    <td className="hidden px-4 py-3 text-muted-foreground md:table-cell">{p.category ?? '—'}</td>
                    <td className="px-4 py-3">{p.isActive ? <Badge tone="success">Active</Badge> : <Badge>Inactive</Badge>}</td>
                    {canManage && (
                      <td className="px-2 py-2 text-right">
                        <Button variant="ghost" size="icon" className="size-8" onClick={() => setEditing(p)} aria-label={`Edit ${p.name}`}>
                          <Pencil aria-hidden />
                        </Button>
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Card>
      )}
      <Dialog open={editing !== null} onOpenChange={(o) => !o && setEditing(null)}>
        {editing && (
          <DialogContent title={editing === 'new' ? 'New product' : `Edit ${editing.name}`} description="Add prices for it in each price book afterwards.">
            <ProductForm product={editing === 'new' ? undefined : editing} onDone={() => setEditing(null)} />
          </DialogContent>
        )}
      </Dialog>
    </div>
  )
}

function ProductForm({ product, onDone }: { product?: ProductDto; onDone: () => void }) {
  const queryClient = useQueryClient()
  const [form, setForm] = useState({
    sku: product?.sku ?? '',
    name: product?.name ?? '',
    description: product?.description ?? '',
    type: (product?.type ?? 'Recurring') as ProductType,
    billingPeriod: (product?.billingPeriod ?? 'Annual') as NonNullable<BillingPeriod>,
    unit: product?.unit ?? 'seat',
    category: product?.category ?? '',
    isActive: product?.isActive ?? true,
  })
  const [saving, setSaving] = useState(false)
  const set = (patch: Partial<typeof form>) => setForm((f) => ({ ...f, ...patch }))

  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    setSaving(true)
    const input = {
      sku: form.sku.trim(),
      name: form.name.trim(),
      description: form.description.trim() || null,
      type: form.type,
      billingPeriod: form.type === 'Recurring' ? form.billingPeriod : null,
      unit: form.unit.trim(),
      category: form.category.trim() || null,
      isActive: form.isActive,
    }
    try {
      if (product) await updateProduct(product.id, input)
      else await createProduct(input)
      await invalidateApi(queryClient, '/api/products', '/api/price-books')
      toast.success(product ? 'Product updated' : 'Product created')
      onDone()
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setSaving(false)
    }
  }

  return (
    <form onSubmit={save} className="grid gap-4 sm:grid-cols-2">
      <Field label="Name" htmlFor="p-name" className="sm:col-span-2">
        <Input id="p-name" value={form.name} onChange={(e) => set({ name: e.target.value })} required maxLength={200} />
      </Field>
      <Field label="SKU" htmlFor="p-sku" hint="Letters, digits, dot, dash, underscore">
        <Input id="p-sku" value={form.sku} onChange={(e) => set({ sku: e.target.value })} required maxLength={64} className="uppercase" />
      </Field>
      <Field label="Unit" htmlFor="p-unit" hint="seat, organization, day…">
        <Input id="p-unit" value={form.unit} onChange={(e) => set({ unit: e.target.value })} required maxLength={30} />
      </Field>
      <Field label="Type" htmlFor="p-type">
        <Select id="p-type" value={form.type} onChange={(e) => set({ type: e.target.value as ProductType })}>
          <option value="Recurring">Recurring subscription</option>
          <option value="OneTime">One-time</option>
        </Select>
      </Field>
      <Field label="Billing period" htmlFor="p-period">
        <Select id="p-period" value={form.billingPeriod} disabled={form.type === 'OneTime'} onChange={(e) => set({ billingPeriod: e.target.value as NonNullable<BillingPeriod> })}>
          <option value="Monthly">Monthly</option>
          <option value="Quarterly">Quarterly</option>
          <option value="Annual">Annual</option>
        </Select>
      </Field>
      <Field label="Category" htmlFor="p-category">
        <Input id="p-category" value={form.category} onChange={(e) => set({ category: e.target.value })} maxLength={60} />
      </Field>
      <div className="flex items-end pb-2">
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={form.isActive} onChange={(e) => set({ isActive: e.target.checked })} className="size-4 accent-[var(--primary)]" />
          Available on new quotes
        </label>
      </div>
      <Field label="Description" htmlFor="p-description" className="sm:col-span-2">
        <Textarea id="p-description" rows={2} value={form.description} onChange={(e) => set({ description: e.target.value })} maxLength={2000} />
      </Field>
      <DialogFooter className="sm:col-span-2">
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" loading={saving}>
          {product ? 'Save changes' : 'Create product'}
        </Button>
      </DialogFooter>
    </form>
  )
}

// ---------------------------------------------------------------- Guardrails

function describeRule(r: DiscountRuleDto) {
  const condition = r.metric === 'DiscountPercent' ? `discount above ${r.threshold}%` : `quote total above ${formatMoney(r.threshold)}`
  return r.action === 'Block' ? `Block when ${condition}` : `${ROLE_LABELS[r.approverRole ?? ''] ?? r.approverRole} approval (step ${r.step}) when ${condition}`
}

function GuardrailsTab({ canManage }: { canManage: boolean }) {
  const queryClient = useQueryClient()
  const rules = useListDiscountRules()
  const [editing, setEditing] = useState<DiscountRuleDto | 'new' | null>(null)
  const [deleting, setDeleting] = useState<DiscountRuleDto | null>(null)

  if (rules.isPending) return <Skeleton className="h-60 w-full" />
  if (rules.isError) return <ErrorState message="Could not load guardrails." onRetry={() => void rules.refetch()} />

  const remove = async () => {
    if (!deleting) return
    try {
      await deleteDiscountRule(deleting.id)
      await invalidateApi(queryClient, '/api/discount-rules')
      toast.success('Guardrail deleted')
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setDeleting(null)
    }
  }

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted-foreground">Rules trigger when a value is strictly above the threshold. Approvals run in step order; same-step approvals run in parallel.</p>
        {canManage && (
          <Button onClick={() => setEditing('new')}>
            <Plus aria-hidden /> New guardrail
          </Button>
        )}
      </div>
      <Card className="divide-y">
        {rules.data.length === 0 && <div className="p-6"><EmptyState title="No guardrails" description="Without guardrails, every quote can be sent without approval." /></div>}
        {rules.data.map((r) => (
          <div key={r.id} className={cn('flex flex-wrap items-center justify-between gap-3 p-4', !r.isActive && 'opacity-60')}>
            <div>
              <p className="font-medium">{r.name}</p>
              <p className="text-sm text-muted-foreground">{describeRule(r)}</p>
            </div>
            <div className="flex items-center gap-2">
              <Badge tone={r.action === 'Block' ? 'danger' : 'warning'}>{r.action === 'Block' ? 'Hard limit' : 'Approval'}</Badge>
              {!r.isActive && <Badge>Inactive</Badge>}
              {canManage && (
                <>
                  <Button variant="ghost" size="icon" className="size-8" onClick={() => setEditing(r)} aria-label={`Edit ${r.name}`}>
                    <Pencil aria-hidden />
                  </Button>
                  <Button variant="ghost" size="icon" className="size-8" onClick={() => setDeleting(r)} aria-label={`Delete ${r.name}`}>
                    <Trash2 aria-hidden />
                  </Button>
                </>
              )}
            </div>
          </div>
        ))}
      </Card>
      <Dialog open={editing !== null} onOpenChange={(o) => !o && setEditing(null)}>
        {editing && (
          <DialogContent title={editing === 'new' ? 'New guardrail' : 'Edit guardrail'}>
            <RuleForm rule={editing === 'new' ? undefined : editing} onDone={() => setEditing(null)} />
          </DialogContent>
        )}
      </Dialog>
      <ConfirmDialog
        open={deleting !== null}
        onOpenChange={(o) => !o && setDeleting(null)}
        title="Delete this guardrail?"
        description="Quotes already approved keep their approvals. New quotes are no longer checked against this rule."
        onConfirm={() => void remove()}
      />
    </div>
  )
}

function RuleForm({ rule, onDone }: { rule?: DiscountRuleDto; onDone: () => void }) {
  const queryClient = useQueryClient()
  const [form, setForm] = useState({
    name: rule?.name ?? '',
    metric: (rule?.metric ?? 'DiscountPercent') as GuardrailMetric,
    threshold: String(rule?.threshold ?? '15'),
    action: (rule?.action ?? 'RequireApproval') as GuardrailAction,
    approverRole: rule?.approverRole ?? ROLES.Finance,
    step: String(rule?.step ?? 1),
    isActive: rule?.isActive ?? true,
  })
  const [saving, setSaving] = useState(false)
  const set = (patch: Partial<typeof form>) => setForm((f) => ({ ...f, ...patch }))

  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    setSaving(true)
    const input = {
      name: form.name.trim(),
      metric: form.metric,
      threshold: Number(form.threshold),
      action: form.action,
      approverRole: form.action === 'RequireApproval' ? form.approverRole : null,
      step: Number(form.step),
      isActive: form.isActive,
    }
    try {
      if (rule) await updateDiscountRule(rule.id, input)
      else await createDiscountRule(input)
      await invalidateApi(queryClient, '/api/discount-rules', '/api/quotes')
      toast.success('Guardrail saved')
      onDone()
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setSaving(false)
    }
  }

  return (
    <form onSubmit={save} className="grid gap-4 sm:grid-cols-2">
      <Field label="Name" htmlFor="r-name" className="sm:col-span-2">
        <Input id="r-name" value={form.name} onChange={(e) => set({ name: e.target.value })} required maxLength={200} placeholder="Discounts above 15% need Finance approval" />
      </Field>
      <Field label="When" htmlFor="r-metric">
        <Select id="r-metric" value={form.metric} onChange={(e) => set({ metric: e.target.value as GuardrailMetric })}>
          <option value="DiscountPercent">Highest line discount (%)</option>
          <option value="QuoteTotal">Quote total (first year)</option>
        </Select>
      </Field>
      <Field label="Is above" htmlFor="r-threshold">
        <Input id="r-threshold" inputMode="decimal" value={form.threshold} onChange={(e) => set({ threshold: e.target.value.replace(/[^\d.]/g, '') })} required />
      </Field>
      <Field label="Then" htmlFor="r-action">
        <Select id="r-action" value={form.action} onChange={(e) => set({ action: e.target.value as GuardrailAction })}>
          <option value="RequireApproval">Require approval</option>
          <option value="Block">Block (hard limit)</option>
        </Select>
      </Field>
      {form.action === 'RequireApproval' ? (
        <>
          <Field label="Approver" htmlFor="r-role">
            <Select id="r-role" value={form.approverRole} onChange={(e) => set({ approverRole: e.target.value })}>
              <option value={ROLES.Finance}>Finance</option>
              <option value={ROLES.Admin}>Administrator</option>
            </Select>
          </Field>
          <Field label="Step" htmlFor="r-step" hint="Lower steps are decided first">
            <Select id="r-step" value={form.step} onChange={(e) => set({ step: e.target.value })}>
              {[1, 2, 3].map((n) => (
                <option key={n}>{n}</option>
              ))}
            </Select>
          </Field>
        </>
      ) : (
        <div />
      )}
      <label className="flex items-center gap-2 text-sm sm:col-span-2">
        <input type="checkbox" checked={form.isActive} onChange={(e) => set({ isActive: e.target.checked })} className="size-4 accent-[var(--primary)]" />
        Active
      </label>
      <DialogFooter className="sm:col-span-2">
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" loading={saving}>
          Save guardrail
        </Button>
      </DialogFooter>
    </form>
  )
}

// ---------------------------------------------------------------- Templates

function TemplatesTab({ canManage }: { canManage: boolean }) {
  const templates = useListQuoteTemplates()
  const [editing, setEditing] = useState<QuoteTemplateDto | 'new' | null>(null)

  if (templates.isPending) return <Skeleton className="h-60 w-full" />
  if (templates.isError) return <ErrorState message="Could not load templates." onRetry={() => void templates.refetch()} />

  return (
    <div className="space-y-3">
      {canManage && (
        <div className="flex justify-end">
          <Button onClick={() => setEditing('new')}>
            <Plus aria-hidden /> New template
          </Button>
        </div>
      )}
      <div className="grid gap-4 md:grid-cols-2">
        {templates.data.map((t) => (
          <Card key={t.id} className="overflow-hidden">
            <div className="h-1.5" style={{ backgroundColor: t.accentColor ?? 'var(--primary)' }} aria-hidden />
            <div className="space-y-2 p-4">
              <div className="flex items-center justify-between gap-2">
                <p className="font-medium">{t.name}</p>
                <div className="flex items-center gap-1">
                  {t.isDefault && <Badge tone="primary">Default</Badge>}
                  {canManage && (
                    <Button variant="ghost" size="icon" className="size-8" onClick={() => setEditing(t)} aria-label={`Edit ${t.name}`}>
                      <Pencil aria-hidden />
                    </Button>
                  )}
                </div>
              </div>
              {t.headerText && <p className="text-sm text-muted-foreground">{t.headerText}</p>}
              <p className="text-xs text-muted-foreground">Accent: {t.accentColor ?? 'workspace brand color'}</p>
            </div>
          </Card>
        ))}
      </div>
      <Dialog open={editing !== null} onOpenChange={(o) => !o && setEditing(null)}>
        {editing && (
          <DialogContent title={editing === 'new' ? 'New quote template' : `Edit ${editing.name}`} className="max-w-2xl">
            <TemplateForm template={editing === 'new' ? undefined : editing} onDone={() => setEditing(null)} />
          </DialogContent>
        )}
      </Dialog>
    </div>
  )
}

function TemplateForm({ template, onDone }: { template?: QuoteTemplateDto; onDone: () => void }) {
  const queryClient = useQueryClient()
  const [form, setForm] = useState({
    name: template?.name ?? '',
    accentColor: template?.accentColor ?? '',
    headerText: template?.headerText ?? '',
    footerText: template?.footerText ?? '',
    defaultTerms: template?.defaultTerms ?? '',
    isDefault: template?.isDefault ?? false,
  })
  const [saving, setSaving] = useState(false)
  const set = (patch: Partial<typeof form>) => setForm((f) => ({ ...f, ...patch }))

  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    setSaving(true)
    const input = {
      name: form.name.trim(),
      accentColor: form.accentColor.trim() || null,
      logoUrl: template?.logoUrl ?? null,
      headerText: form.headerText.trim() || null,
      footerText: form.footerText.trim() || null,
      defaultTerms: form.defaultTerms.trim() || null,
      isDefault: form.isDefault,
    }
    try {
      if (template) await updateQuoteTemplate(template.id, input)
      else await createQuoteTemplate(input)
      await invalidateApi(queryClient, '/api/quote-templates')
      toast.success('Template saved')
      onDone()
    } catch (error) {
      toast.error(problemMessage(error))
    } finally {
      setSaving(false)
    }
  }

  return (
    <form onSubmit={save} className="grid gap-4 sm:grid-cols-2">
      <Field label="Name" htmlFor="t-name">
        <Input id="t-name" value={form.name} onChange={(e) => set({ name: e.target.value })} required maxLength={120} />
      </Field>
      <Field label="Accent color" htmlFor="t-color" hint="Hex, e.g. #0F766E. Blank uses the workspace color.">
        <div className="flex gap-2">
          <Input id="t-color" value={form.accentColor} onChange={(e) => set({ accentColor: e.target.value })} placeholder="#0F766E" maxLength={7} />
          <span className="size-9 shrink-0 rounded-md border" style={{ backgroundColor: /^#[0-9a-f]{6}$/i.test(form.accentColor) ? form.accentColor : 'var(--primary)' }} aria-hidden />
        </div>
      </Field>
      <Field label="Intro text" htmlFor="t-header" className="sm:col-span-2">
        <Textarea id="t-header" rows={2} value={form.headerText} onChange={(e) => set({ headerText: e.target.value })} maxLength={2000} />
      </Field>
      <Field label="Default terms" htmlFor="t-terms" className="sm:col-span-2">
        <Textarea id="t-terms" rows={5} className="text-xs" value={form.defaultTerms} onChange={(e) => set({ defaultTerms: e.target.value })} maxLength={8000} />
      </Field>
      <Field label="Footer" htmlFor="t-footer" className="sm:col-span-2">
        <Input id="t-footer" value={form.footerText} onChange={(e) => set({ footerText: e.target.value })} maxLength={2000} />
      </Field>
      <label className="flex items-center gap-2 text-sm sm:col-span-2">
        <input type="checkbox" checked={form.isDefault} disabled={template?.isDefault} onChange={(e) => set({ isDefault: e.target.checked })} className="size-4 accent-[var(--primary)]" />
        Default for new quotes
      </label>
      <DialogFooter className="sm:col-span-2">
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" loading={saving}>
          Save template
        </Button>
      </DialogFooter>
    </form>
  )
}
