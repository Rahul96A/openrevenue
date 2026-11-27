import { useEffect, useRef, useState } from 'react'
import { Link, useNavigate } from '@tanstack/react-router'
import { ArrowLeft, MailCheck, Send } from 'lucide-react'
import { requestMagicLink } from '@/api/generated/endpoints/auth/auth'
import { ApiError } from '@/api/http'
import { Logo } from '@/components/brand/Logo'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/form'
import { Card, CardContent, CardDescription, CardHeader, CardTitle, ErrorState, Input, Skeleton } from '@/components/ui/primitives'
import { useAuth } from '@/lib/auth'

export interface PortalSignInSearch {
  email?: string
  token?: string
}

/**
 * Passwordless sign-in for customers. Without a token: request a one-time link by email.
 * With ?email&token (the emailed link): redeem it once and go to the portal.
 */
export function PortalSignInPage({ search }: { search: PortalSignInSearch }) {
  return (
    <div className="flex min-h-dvh items-center justify-center bg-muted/30 p-6">
      <div className="w-full max-w-sm space-y-6">
        <Logo />
        {search.email && search.token ? <Redeem email={search.email} token={search.token} /> : <RequestLink initialEmail={search.email} />}
        <Link to="/login" className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
          <ArrowLeft className="size-4" aria-hidden /> Sign in with a password instead
        </Link>
      </div>
    </div>
  )
}

function Redeem({ email, token }: { email: string; token: string }) {
  const { signInWithMagicLink } = useAuth()
  const navigate = useNavigate()
  const [error, setError] = useState<string | null>(null)
  const started = useRef(false)

  useEffect(() => {
    if (started.current) return // links are single-use: never redeem twice (React strict mode runs effects twice)
    started.current = true
    signInWithMagicLink(email, token)
      .then(() => navigate({ to: '/portal', replace: true }))
      .catch((e) =>
        setError(e instanceof ApiError && e.status === 401 ? 'This sign-in link has already been used or has expired.' : 'We couldn’t sign you in. Please try again.'),
      )
  }, [email, token, signInWithMagicLink, navigate])

  if (error)
    return (
      <Card>
        <CardHeader>
          <CardTitle>Link not valid</CardTitle>
          <CardDescription>{error}</CardDescription>
        </CardHeader>
        <CardContent>
          <RequestLink initialEmail={email} embedded />
        </CardContent>
      </Card>
    )

  return (
    <Card aria-busy="true">
      <CardHeader>
        <CardTitle>Signing you in…</CardTitle>
      </CardHeader>
      <CardContent>
        <Skeleton className="h-4 w-2/3" />
      </CardContent>
    </Card>
  )
}

function RequestLink({ initialEmail, embedded = false }: { initialEmail?: string; embedded?: boolean }) {
  const [email, setEmail] = useState(initialEmail ?? '')
  const [state, setState] = useState<'idle' | 'sending' | 'sent' | 'error'>('idle')
  const valid = /^\S+@\S+\.\S+$/.test(email.trim())

  const form = (
    <form
      className="space-y-4"
      onSubmit={async (e) => {
        e.preventDefault()
        setState('sending')
        try {
          await requestMagicLink({ email: email.trim() })
          setState('sent')
        } catch {
          setState('error')
        }
      }}
    >
      {state === 'sent' ? (
        <div role="status" className="flex gap-3 rounded-lg border border-success/30 bg-success/10 p-3 text-sm">
          <MailCheck className="mt-0.5 size-4 shrink-0 text-success" aria-hidden />
          <p>
            If <strong>{email.trim()}</strong> has portal access, a sign-in link is on its way. It works once and expires in 15 minutes.
          </p>
        </div>
      ) : (
        <>
          {state === 'error' && <ErrorState message="Too many requests or the server is unreachable. Try again in a minute." />}
          <Field label="Work email" htmlFor="ml-email">
            <Input id="ml-email" type="email" autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} autoFocus={!embedded} />
          </Field>
          <Button type="submit" className="w-full" disabled={!valid} loading={state === 'sending'}>
            <Send aria-hidden /> Email me a sign-in link
          </Button>
        </>
      )}
    </form>
  )

  if (embedded) return form
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-xl">Customer portal</CardTitle>
        <CardDescription>View invoices, download PDFs and pay online. No password needed.</CardDescription>
      </CardHeader>
      <CardContent>{form}</CardContent>
    </Card>
  )
}
