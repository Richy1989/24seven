// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import i18next from 'i18next'
import { startI18n } from '../i18n'
import { apiFetch } from './http'
import { saveLanguage } from './profile'

describe('the language the server answers in', () => {
  beforeAll(startI18n)
  afterEach(async () => {
    vi.unstubAllGlobals()
    await i18next.changeLanguage('en')
  })

  it('is the one shown, sent with every call beside its own headers', async () => {
    const fetched = vi.fn().mockResolvedValue(new Response())
    vi.stubGlobal('fetch', fetched)
    await i18next.changeLanguage('de')
    await apiFetch('/api/x', { method: 'PUT', headers: { 'Content-Type': 'text/plain' } })
    expect(fetched).toHaveBeenCalledWith('/api/x', {
      method: 'PUT',
      headers: { 'Accept-Language': 'de', 'Content-Type': 'text/plain' },
    })
  })

  it('is told to the server when picked, and being offline is no error', async () => {
    const fetched = vi.fn().mockRejectedValue(new TypeError('offline'))
    vi.stubGlobal('fetch', fetched)
    await i18next.changeLanguage('de')
    await saveLanguage()
    expect(fetched.mock.calls[0][0]).toBe('/api/profile/language')
    expect(fetched.mock.calls[0][1].body).toBe('{"language":"de"}')
  })
})
