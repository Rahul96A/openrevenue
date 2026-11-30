import { useEffect } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import { toast } from 'sonner'
import { invalidateApi } from '@/lib/api-helpers'
import { useAuth } from '@/lib/auth'

interface InvoiceEvent {
  invoiceId: string
  number: string
  companyId?: string
  companyName?: string
  amount?: number
  currency?: string
}

const baseUrl = import.meta.env.VITE_API_BASE_URL ?? ''
const HIDDEN_DISCONNECT_MS = 2 * 60_000

/**
 * Live billing updates over SignalR: staff see every invoice/payment in the workspace, customers only their company's.
 * Refreshes cached lists and shows a short toast. Connection failures are silent — the app works without it.
 */
export function useRealtimeUpdates({ audience }: { audience: 'staff' | 'customer' }) {
  const { accessToken } = useAuth()
  const queryClient = useQueryClient()

  useEffect(() => {
    if (!accessToken) return
    const connection = new HubConnectionBuilder()
      .withUrl(`${baseUrl}/hubs/notifications`, { accessTokenFactory: () => accessToken })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.None)
      .build()

    const refresh = () => invalidateApi(queryClient, '/api/invoices', '/api/subscriptions', '/api/portal', '/api/dashboard', '/api/reports', '/api/activities')
    const describe = (e: InvoiceEvent) => (e.amount !== undefined && e.currency ? `${e.number} · ${new Intl.NumberFormat(undefined, { style: 'currency', currency: e.currency }).format(e.amount)}` : e.number)

    connection.on('invoiceCreated', (e: InvoiceEvent) => {
      void refresh()
      if (audience === 'customer') toast.info(`New invoice ${e.number}`)
    })
    connection.on('invoicePaid', (e: InvoiceEvent) => {
      void refresh()
      toast.success(audience === 'staff' ? `Payment received: ${describe(e)}${e.companyName ? ` from ${e.companyName}` : ''}` : `${e.number} is paid — thank you!`)
    })
    connection.on('paymentRecorded', (e: InvoiceEvent) => {
      void refresh()
      if (audience === 'staff') toast.success(`Partial payment received: ${describe(e)}`)
    })

    const start = () =>
      connection.start().catch(() => {
        // Hub unavailable (e.g. API restarting): automatic reconnect only applies after a first connection, so stay quiet.
      })
    let idleTimer: ReturnType<typeof setTimeout> | undefined
    const onVisibility = () => {
      clearTimeout(idleTimer)
      if (document.hidden) {
        idleTimer = setTimeout(() => void connection.stop(), HIDDEN_DISCONNECT_MS)
      } else if (connection.state === HubConnectionState.Disconnected) {
        void start().then(refresh)
      }
    }

    void start()
    document.addEventListener('visibilitychange', onVisibility)
    return () => {
      clearTimeout(idleTimer)
      document.removeEventListener('visibilitychange', onVisibility)
      void connection.stop()
    }
  }, [accessToken, audience, queryClient])
}
