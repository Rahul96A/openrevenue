import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { login as loginRequest, verifyMagicLink } from '@/api/generated/endpoints/auth/auth'
import type { AuthResponse, UserDto } from '@/api/generated/model'
import { setAccessToken, UNAUTHORIZED_EVENT } from '@/api/http'

const STORAGE_KEY = 'openrevenue.session'

interface Session {
  accessToken: string
  expiresAt: string
  user: UserDto
}

export interface AuthContextValue {
  user: UserDto | null
  isAuthenticated: boolean
  hasRole: (...roles: string[]) => boolean
  login: (email: string, password: string) => Promise<UserDto>
  /** Customer portal sign-in from an emailed one-time link. */
  signInWithMagicLink: (email: string, token: string) => Promise<UserDto>
  /** Short-lived access token for SignalR (sent as a query parameter on the websocket). */
  accessToken: string | null
  logout: () => void
}

const AuthContext = createContext<AuthContextValue | null>(null)

function loadSession(): Session | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (!raw) return null
    const session = JSON.parse(raw) as Session
    if (new Date(session.expiresAt).getTime() <= Date.now()) {
      localStorage.removeItem(STORAGE_KEY)
      return null
    }
    return session
  } catch {
    return null
  }
}

// Initialise the HTTP client synchronously so the first queries are authenticated.
const initialSession = loadSession()
setAccessToken(initialSession?.accessToken ?? null)

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(initialSession)
  const queryClient = useQueryClient()

  const logout = useCallback(() => {
    localStorage.removeItem(STORAGE_KEY)
    setAccessToken(null)
    setSession(null)
    queryClient.clear()
  }, [queryClient])

  const startSession = useCallback((response: AuthResponse) => {
    const next: Session = { accessToken: response.accessToken, expiresAt: response.expiresAt, user: response.user }
    localStorage.setItem(STORAGE_KEY, JSON.stringify(next))
    setAccessToken(next.accessToken)
    setSession(next)
    return response.user
  }, [])

  const login = useCallback(async (email: string, password: string) => startSession(await loginRequest({ email, password })), [startSession])

  const signInWithMagicLink = useCallback(
    async (email: string, token: string) => startSession(await verifyMagicLink({ email, token })),
    [startSession],
  )

  // Any 401 from the API with a token means the session is no longer valid.
  useEffect(() => {
    window.addEventListener(UNAUTHORIZED_EVENT, logout)
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, logout)
  }, [logout])

  // Log out when the token expires while the tab is open.
  useEffect(() => {
    if (!session) return
    const ms = new Date(session.expiresAt).getTime() - Date.now()
    const timer = window.setTimeout(logout, Math.max(ms, 0))
    return () => window.clearTimeout(timer)
  }, [session, logout])

  const value = useMemo<AuthContextValue>(
    () => ({
      user: session?.user ?? null,
      isAuthenticated: session !== null,
      hasRole: (...roles) => roles.some((r) => session?.user.roles.includes(r)),
      login,
      signInWithMagicLink,
      accessToken: session?.accessToken ?? null,
      logout,
    }),
    [session, login, signInWithMagicLink, logout],
  )

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

// eslint-disable-next-line react-refresh/only-export-components
export function useAuth() {
  const ctx = useContext(AuthContext)
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider')
  return ctx
}
