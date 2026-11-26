import { defineConfig } from 'orval'

// Regenerate with `npm run gen:api` (builds the API in Debug, which emits openapi/openrevenue.json).
export default defineConfig({
  openrevenue: {
    input: { target: './openapi/openrevenue.json' },
    output: {
      mode: 'tags-split',
      target: 'src/api/generated/endpoints',
      schemas: 'src/api/generated/model',
      client: 'react-query',
      httpClient: 'fetch',
      clean: true,
      override: {
        mutator: { path: 'src/api/http.ts', name: 'apiFetch' },
        fetch: { includeHttpResponseReturnType: false },
      },
    },
  },
})
