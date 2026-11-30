import { useState } from 'react'
import { useForm } from 'react-hook-form'
import { zodResolver } from '@hookform/resolvers/zod'
import { z } from 'zod'
import { Link } from '@tanstack/react-router'
import { ArrowRight, FileSignature, LineChart, Receipt } from 'lucide-react'
import { ApiError } from '@/api/http'
import { Logo } from '@/components/brand/Logo'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle, ErrorState, Input, Label } from '@/components/ui/primitives'
import { useAuth } from '@/lib/auth'
import { ROLE_LABELS } from '@/lib/roles'

const schema = z.object({
  email: z.email('Enter a valid email address'),
  password: z.string().min(1, 'Password is required'),
})
type FormValues = z.infer<typeof schema>

/** Seeded demo personas (see README). Shown on the sign-in screen to make client demos fast. */
const DEMO_ACCOUNTS = [
  { email: 'admin@northwind.test', name: 'Avery Admin', role: 'Admin' },
  { email: 'sam.rivera@northwind.test', name: 'Sam Rivera', role: 'SalesRep' },
  { email: 'finance@northwind.test', name: 'Morgan Patel', role: 'Finance' },
  { email: 'buyer@acme.test', name: 'Riley Chen · Acme', role: 'Customer' },
] as const
const DEMO_PASSWORD = 'Demo123!'
const showDemoAccounts = import.meta.env.VITE_SHOW_DEMO_ACCOUNTS !== 'false'
/** Hosted demos use a generated password, so picking an account fills in only the email there. */
const autofillDemoPassword = import.meta.env.VITE_DEMO_PASSWORD_AUTOFILL !== 'false'

export function LoginPage() {
  const { login } = useAuth()
  const [formError, setFormError] = useState<string | null>(null)

  const {
    register,
    handleSubmit,
    setValue,
    setFocus,
    formState: { errors, isSubmitting },
  } = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: { email: '', password: '' } })

  const onSubmit = handleSubmit(async ({ email, password }) => {
    setFormError(null)
    try {
      // The router re-runs guards when the session changes; the /login guard then redirects to `search.redirect`.
      await login(email, password)
    } catch (error) {
      setFormError(
        error instanceof ApiError && error.status === 401
          ? 'That email and password combination was not recognised.'
          : error instanceof ApiError && error.status === 429
            ? 'Too many attempts. Please wait a minute and try again.'
            : 'Could not reach the server. Is the API running?',
      )
    }
  })

  const fillDemoAccount = (email: string) => {
    setValue('email', email, { shouldValidate: true })
    if (autofillDemoPassword) {
      setValue('password', DEMO_PASSWORD, { shouldValidate: true })
    } else {
      setFocus('password')
    }
  }

  return (
    <div className="grid min-h-dvh lg:grid-cols-[1.1fr_1fr]">
      <aside className="relative hidden flex-col justify-between overflow-hidden bg-sidebar p-10 text-sidebar-foreground lg:flex">
        <Logo inverted />
        <div className="max-w-md space-y-6">
          <h1 className="text-3xl font-semibold leading-tight tracking-tight">
            From first quote to cash collected — in one open platform.
          </h1>
          <ul className="space-y-4 text-sidebar-muted">
            <li className="flex gap-3">
              <FileSignature className="mt-0.5 size-5 text-accent" aria-hidden />
              Configure, price and quote with guardrails, approvals and built-in e-signature.
            </li>
            <li className="flex gap-3">
              <Receipt className="mt-0.5 size-5 text-accent" aria-hidden />
              Subscriptions, invoices and online payments without stitching tools together.
            </li>
            <li className="flex gap-3">
              <LineChart className="mt-0.5 size-5 text-accent" aria-hidden />
              Revenue reporting and AI agents that draft — while people stay in control.
            </li>
          </ul>
        </div>
        <p className="text-xs text-sidebar-muted">MIT-licensed · self-hosted · bring your own Azure OpenAI</p>
      </aside>

      <main className="flex items-center justify-center p-6">
        <div className="w-full max-w-sm space-y-6">
          <Logo className="lg:hidden" />
          <Card>
            <CardHeader>
              <CardTitle className="text-xl">Sign in</CardTitle>
              <CardDescription>Use your OpenRevenue workspace account.</CardDescription>
            </CardHeader>
            <CardContent>
              <form onSubmit={onSubmit} noValidate className="space-y-4">
                {formError && <ErrorState title="Sign-in failed" message={formError} />}
                <div className="space-y-2">
                  <Label htmlFor="email">Email</Label>
                  <Input
                    id="email"
                    type="email"
                    autoComplete="username"
                    aria-invalid={!!errors.email}
                    aria-describedby={errors.email ? 'email-error' : undefined}
                    {...register('email')}
                  />
                  {errors.email && (
                    <p id="email-error" className="text-xs text-destructive">
                      {errors.email.message}
                    </p>
                  )}
                </div>
                <div className="space-y-2">
                  <Label htmlFor="password">Password</Label>
                  <Input
                    id="password"
                    type="password"
                    autoComplete="current-password"
                    aria-invalid={!!errors.password}
                    aria-describedby={errors.password ? 'password-error' : undefined}
                    {...register('password')}
                  />
                  {errors.password && (
                    <p id="password-error" className="text-xs text-destructive">
                      {errors.password.message}
                    </p>
                  )}
                </div>
                <Button type="submit" className="w-full" loading={isSubmitting}>
                  Sign in <ArrowRight aria-hidden />
                </Button>
              </form>
              <p className="mt-4 border-t pt-4 text-center text-sm text-muted-foreground">
                Customer?{' '}
                <Link to="/portal/sign-in" className="font-medium text-primary hover:underline">
                  Email me a sign-in link
                </Link>
              </p>
            </CardContent>
          </Card>

          {showDemoAccounts && (
            <section aria-labelledby="demo-accounts" className="space-y-2">
              <h2 id="demo-accounts" className="text-xs font-medium uppercase tracking-wide text-muted-foreground">
                Demo accounts
              </h2>
              <div className="grid gap-2">
                {DEMO_ACCOUNTS.map((account) => (
                  <button
                    key={account.email}
                    type="button"
                    onClick={() => fillDemoAccount(account.email)}
                    className="flex items-center justify-between rounded-lg border bg-card px-3 py-2 text-left text-sm transition-colors hover:bg-muted"
                  >
                    <span>
                      <span className="block font-medium">{account.name}</span>
                      <span className="block text-xs text-muted-foreground">{account.email}</span>
                    </span>
                    <span className="text-xs text-muted-foreground">{ROLE_LABELS[account.role]}</span>
                  </button>
                ))}
              </div>
            </section>
          )}
        </div>
      </main>
    </div>
  )
}
