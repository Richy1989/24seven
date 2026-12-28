import i18next from 'i18next'

/** The server answers in the language it is asked in: the one shown here, not the browser's. */
export function languageHeader(): Record<string, string> {
  return i18next.language ? { 'Accept-Language': i18next.language } : {}
}

/** `fetch` for our own server. */
export function apiFetch(url: string, init: RequestInit = {}): Promise<Response> {
  return fetch(url, { ...init, headers: { ...languageHeader(), ...(init.headers as Record<string, string> | undefined) } })
}
