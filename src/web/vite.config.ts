import path from 'node:path'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// In dev, the Vite server proxies API/SignalR/docs traffic to the .NET API so the browser
// sees a single origin (same as the nginx container in docker compose).
const apiTarget = process.env.API_PROXY_TARGET ?? 'http://localhost:5080'

export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: { '@': path.resolve(import.meta.dirname, 'src') },
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': apiTarget,
      '/hubs': { target: apiTarget, ws: true },
      '/openapi': apiTarget,
      '/scalar': apiTarget,
      '/health': apiTarget,
    },
  },
})
