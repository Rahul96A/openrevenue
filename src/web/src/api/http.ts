/**
 * Fetch wrapper used by the orval-generated client: attaches the JWT, parses JSON and
 * turns RFC 7807 problem responses into ApiError.
 */
export interface ProblemDetails {
  type?: string
  title?: string
  status?: number
  detail?: string
  code?: string
  errors?: Record<string, string[]>
}

export class ApiError extends Error {
  readonly status: number
  readonly problem: ProblemDetails

  constructor(status: number, problem: ProblemDetails) {
    super(problem.detail ?? problem.title ?? `Request failed (${status})`)
    this.name = 'ApiError'
    this.status = status
    this.problem = problem
  }
}

export const UNAUTHORIZED_EVENT = 'openrevenue:unauthorized'

let accessToken: string | null = null

export function setAccessToken(token: string | null) {
  accessToken = token
}

const baseUrl = import.meta.env.VITE_API_BASE_URL ?? ''

export async function apiFetch<T>(url: string, options: RequestInit = {}): Promise<T> {
  const headers = new Headers(options.headers)
  headers.set('Accept', 'application/json')
  if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)

  const response = await fetch(`${baseUrl}${url}`, { ...options, headers })

  if (!response.ok) {
    let problem: ProblemDetails = { status: response.status, title: response.statusText }
    try {
      problem = { ...problem, ...((await response.json()) as ProblemDetails) }
    } catch {
      // Non-JSON error body — keep the status text.
    }
    if (response.status === 401 && accessToken) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
    }
    throw new ApiError(response.status, problem)
  }

  if (response.status === 204) return undefined as T
  const contentType = response.headers.get('content-type') ?? ''
  return (contentType.includes('json') ? await response.json() : await response.text()) as T
}

export default apiFetch
