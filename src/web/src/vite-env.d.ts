/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Optional absolute API origin. Empty = same origin (Vite proxy / nginx). */
  readonly VITE_API_BASE_URL?: string
  /** Set to "false" to hide the demo account picker on the sign-in screen. */
  readonly VITE_SHOW_DEMO_ACCOUNTS?: string
  /** Set to "false" when the demo accounts don't use the public Demo123! password (hosted demo). */
  readonly VITE_DEMO_PASSWORD_AUTOFILL?: string
}

interface ImportMeta {
  readonly env: ImportMetaEnv
}
