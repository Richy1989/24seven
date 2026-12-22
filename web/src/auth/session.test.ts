import { beforeEach, describe, expect, it, vi } from 'vitest'

// The tokens live in localStorage and the refresh in fetch: both stand-ins here.
const tokens = (over: Partial<Record<'accessToken' | 'refreshToken' | 'accessTokenExpiresAt', string>> = {}) => ({
  accessToken: 'old',
  refreshToken: 'r1',
  accessTokenExpiresAt: new Date(Date.now() + 10_000).toISOString(), // still valid, due for a refresh
  refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
  ...over,
})
let stored: ReturnType<typeof tokens> | null
vi.mock('./authStorage', () => ({
  getTokens: () => stored,
  setTokens: (t: typeof stored) => {
    stored = t
  },
}))

const expired = vi.fn()
const answer = (status: number, body: unknown = {}) =>
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify(body), { status })))

describe('ensureAccessToken', () => {
  beforeEach(() => {
    stored = tokens()
    expired.mockClear()
    vi.stubGlobal('window', { dispatchEvent: expired })
    vi.stubGlobal('navigator', {})
  })

  it.each([429, 500, 502, 503, 400])('stays signed in when the server answers %i', async (status) => {
    answer(status)
    const { ensureAccessToken } = await import('./session')
    expect(await ensureAccessToken()).toBe('old')
    expect(stored?.refreshToken).toBe('r1')
    expect(expired).not.toHaveBeenCalled()
  })

  it('stays signed in while offline, without a token once the old one is over', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('offline'))))
    const { ensureAccessToken } = await import('./session')
    expect(await ensureAccessToken()).toBe('old')
    stored = tokens({ accessTokenExpiresAt: new Date(Date.now() - 1000).toISOString() })
    expect(await ensureAccessToken()).toBeNull()
    expect(stored).not.toBeNull()
  })

  it('signs out when the session itself is over', async () => {
    answer(401)
    const { ensureAccessToken } = await import('./session')
    expect(await ensureAccessToken()).toBeNull()
    expect(stored).toBeNull()
    expect(expired).toHaveBeenCalledOnce()
  })

  it('stores the new pair', async () => {
    answer(200, tokens({ accessToken: 'new', refreshToken: 'r2' }))
    const { ensureAccessToken } = await import('./session')
    expect(await ensureAccessToken()).toBe('new')
    expect(stored?.refreshToken).toBe('r2')
  })
})
