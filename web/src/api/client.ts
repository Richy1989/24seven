import createClient, { type Middleware } from 'openapi-fetch'
import type { paths } from './schema'
import { ensureAccessToken } from '../auth/session'
import { languageHeader } from './http'

// Attaches a valid JWT to every request, refreshing it first if it's about to expire, and the language to answer in.
const authMiddleware: Middleware = {
  async onRequest({ request }) {
    const token = await ensureAccessToken()
    if (token) {
      request.headers.set('Authorization', `Bearer ${token}`)
    }
    for (const [name, value] of Object.entries(languageHeader())) request.headers.set(name, value)
    return request
  },
}

/**
 * Fully-typed API client. Request bodies and responses are inferred from the generated
 * OpenAPI schema, so the client stays in lock-step with the backend. Same-origin base
 * URL ("/") works with the Vite dev proxy and with the SPA served by the backend in prod.
 */
export const api = createClient<paths>({ baseUrl: '/' })
api.use(authMiddleware)
