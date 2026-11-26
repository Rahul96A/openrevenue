/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Optional absolute API origin. Empty = same origin (Vite proxy / nginx). */
  readonly VITE_API_BASE_URL?: string
  /** Set to "false" to hide the demo account picker on the sign-in screen. */
  readonly VITE_SHOW_DEMO_ACCOUNTS?: string
}

interface ImportMeta {
  readonly env: ImportMetaEnv
}
