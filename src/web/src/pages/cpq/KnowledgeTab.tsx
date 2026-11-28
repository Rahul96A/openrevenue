import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { BookOpen, Pencil, Plus, RefreshCw } from 'lucide-react'
import { toast } from 'sonner'
import { createKnowledgeArticle, reindexKnowledge, updateKnowledgeArticle, useListKnowledgeArticles } from '@/api/generated/endpoints/knowledge-base/knowledge-base'
import type { KnowledgeArticleDto, KnowledgeArticleInput } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFooter } from '@/components/ui/dialog'
import { Field, Textarea } from '@/components/ui/form'
import { Badge, Card, EmptyState, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { invalidateApi, problemMessage } from '@/lib/api-helpers'

/** FAQ and terms the Closing Agent may cite on public quote pages (retrieved with pgvector). */
export function KnowledgeTab({ canManage }: { canManage: boolean }) {
  const queryClient = useQueryClient()
  const articles = useListKnowledgeArticles()
  const [editing, setEditing] = useState<KnowledgeArticleDto | 'new' | null>(null)
  const [reindexing, setReindexing] = useState(false)

  if (articles.isPending) return <Skeleton className="h-60 w-full" />
  if (articles.isError) return <ErrorState message="Could not load the knowledge base." onRetry={() => void articles.refetch()} />

  return (
    <div className="space-y-4">
      <div className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
        <p className="max-w-2xl text-sm text-muted-foreground">
          The Closing Agent answers customer questions on quote pages only from these published articles and the quote itself. Anything it can't answer goes to the account manager.
        </p>
        {canManage && (
          <div className="flex gap-2">
            <Button
              variant="outline"
              loading={reindexing}
              onClick={async () => {
                setReindexing(true)
                try {
                  const n = await reindexKnowledge()
                  toast.success(n > 0 ? `${n} new or changed passages embedded` : 'Everything is already indexed')
                } catch (error) {
                  toast.error(problemMessage(error))
                } finally {
                  setReindexing(false)
                }
              }}
            >
              <RefreshCw aria-hidden /> Re-index
            </Button>
            <Button onClick={() => setEditing('new')}>
              <Plus aria-hidden /> Add article
            </Button>
          </div>
        )}
      </div>

      {articles.data.length === 0 ? (
        <EmptyState icon={<BookOpen />} title="No articles yet" description="Without articles, the Closing Agent escalates every policy question to the rep." />
      ) : (
        <div className="grid gap-3 md:grid-cols-2">
          {articles.data.map((a) => (
            <Card key={a.id} className="p-4">
              <div className="flex items-start justify-between gap-2">
                <div>
                  <p className="font-medium">{a.title}</p>
                  <div className="mt-1 flex gap-1">
                    <Badge>{a.category}</Badge>
                    {!a.isPublished && <Badge tone="warning">Draft</Badge>}
                  </div>
                </div>
                {canManage && (
                  <Button variant="ghost" size="icon" aria-label={`Edit ${a.title}`} onClick={() => setEditing(a)}>
                    <Pencil />
                  </Button>
                )}
              </div>
              <p className="mt-2 line-clamp-4 whitespace-pre-line text-sm text-muted-foreground">{a.body}</p>
            </Card>
          ))}
        </div>
      )}

      <Dialog open={editing !== null} onOpenChange={(open) => !open && setEditing(null)}>
        {editing !== null && (
          <DialogContent title={editing === 'new' ? 'Add article' : `Edit “${editing.title}”`} className="max-w-2xl">
            <ArticleForm
              article={editing === 'new' ? null : editing}
              onDone={() => setEditing(null)}
              onSave={async (input) => {
                if (editing === 'new') await createKnowledgeArticle(input)
                else await updateKnowledgeArticle(editing.id, input)
                await invalidateApi(queryClient, '/api/knowledge')
                toast.success('Article saved and re-indexed')
              }}
            />
          </DialogContent>
        )}
      </Dialog>
    </div>
  )
}

function ArticleForm({ article, onDone, onSave }: { article: KnowledgeArticleDto | null; onDone: () => void; onSave: (input: KnowledgeArticleInput) => Promise<void> }) {
  const [title, setTitle] = useState(article?.title ?? '')
  const [category, setCategory] = useState(article?.category ?? 'General')
  const [body, setBody] = useState(article?.body ?? '')
  const [isPublished, setPublished] = useState(article?.isPublished ?? true)
  const [saving, setSaving] = useState(false)
  return (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setSaving(true)
        try {
          await onSave({ title: title.trim(), category: category.trim(), body: body.trim(), isPublished })
          onDone()
        } catch (error) {
          toast.error(problemMessage(error))
        } finally {
          setSaving(false)
        }
      }}
    >
      <div className="grid gap-4 sm:grid-cols-[1fr_12rem]">
        <Field label="Title" htmlFor="ka-title">
          <Input id="ka-title" maxLength={200} value={title} onChange={(e) => setTitle(e.target.value)} autoFocus />
        </Field>
        <Field label="Category" htmlFor="ka-category">
          <Input id="ka-category" maxLength={60} value={category} onChange={(e) => setCategory(e.target.value)} />
        </Field>
      </div>
      <Field label="Body" htmlFor="ka-body" hint="Plain text. Separate paragraphs with a blank line; each is retrieved on its own.">
        <Textarea id="ka-body" rows={10} maxLength={8000} value={body} onChange={(e) => setBody(e.target.value)} />
      </Field>
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={isPublished} onChange={(e) => setPublished(e.target.checked)} className="size-4" />
        Published (the Closing Agent may cite it)
      </label>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onDone}>
          Cancel
        </Button>
        <Button type="submit" disabled={!title.trim() || !body.trim() || !category.trim()} loading={saving}>
          Save
        </Button>
      </DialogFooter>
    </form>
  )
}
