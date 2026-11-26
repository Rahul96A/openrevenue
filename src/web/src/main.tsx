import { StrictMode, useEffect } from 'react'
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { RouterProvider } from '@tanstack/react-router'
import { Toaster } from 'sonner'
import { ApiError } from '@/api/http'
import { AuthProvider, useAuth } from '@/lib/auth'
import { ThemeProvider, useTheme } from '@/lib/theme'
import { router } from '@/router'
import './index.css'

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 30_000,
      refetchOnWindowFocus: false,
      // Don't retry client errors (401/403/404/422) — only transient failures.
      retry: (failureCount, error) => !(error instanceof ApiError && error.status < 500) && failureCount < 2,
    },
  },
})

function App() {
  const auth = useAuth()
  const { resolved } = useTheme()

  // Re-run route guards whenever the session changes (login, logout, expiry).
  useEffect(() => {
    void router.invalidate()
  }, [auth.isAuthenticated])

  return (
    <>
      <RouterProvider router={router} context={{ auth }} />
      <Toaster theme={resolved} richColors closeButton position="top-right" />
    </>
  )
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ThemeProvider>
      <QueryClientProvider client={queryClient}>
        <AuthProvider>
          <App />
        </AuthProvider>
      </QueryClientProvider>
    </ThemeProvider>
  </StrictMode>,
)
