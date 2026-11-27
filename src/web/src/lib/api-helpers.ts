import type { QueryClient } from '@tanstack/react-query'
import type { FieldValues, Path, UseFormSetError } from 'react-hook-form'
import { ApiError } from '@/api/http'

/** Invalidates every cached query whose URL key starts with one of the given API prefixes. */
export function invalidateApi(queryClient: QueryClient, ...prefixes: string[]) {
  return queryClient.invalidateQueries({
    predicate: (query) => {
      const key = query.queryKey[0]
      return typeof key === 'string' && prefixes.some((prefix) => key.startsWith(prefix))
    },
  })
}

export function problemMessage(error: unknown, fallback = 'Something went wrong. Please try again.') {
  if (error instanceof ApiError) {
    if (error.status === 403) return 'You don’t have permission to do that.'
    const firstFieldError = error.problem.errors ? Object.values(error.problem.errors).flat()[0] : undefined
    return firstFieldError ?? error.problem.detail ?? error.problem.title ?? fallback
  }
  return fallback
}

/**
 * Copies server-side validation errors ("input.Name" → "name") onto react-hook-form fields.
 * Returns true when at least one field error was applied.
 */
export function applyFieldErrors<T extends FieldValues>(error: unknown, setError: UseFormSetError<T>, fields: readonly string[]) {
  if (!(error instanceof ApiError) || !error.problem.errors) return false
  let applied = false
  for (const [key, messages] of Object.entries(error.problem.errors)) {
    const leaf = key.split('.').pop() ?? key
    const field = fields.find((f) => f.toLowerCase() === leaf.toLowerCase())
    if (field && messages[0]) {
      setError(field as Path<T>, { type: 'server', message: messages[0] })
      applied = true
    }
  }
  return applied
}

/** Converts empty form strings to null for API inputs. */
export const emptyToNull = (value: string | null | undefined) => (value && value.trim() !== '' ? value.trim() : null)

export const numberOrNull = (value: string | number | null | undefined) => {
  if (value === null || value === undefined || value === '') return null
  const n = typeof value === 'number' ? value : Number(value)
  return Number.isFinite(n) ? n : null
}
