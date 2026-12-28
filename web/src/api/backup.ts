import i18next from 'i18next'
import type { components } from './schema'
import { authHeaders } from '../auth/session'
import { problemMessage } from './errors'
import { apiFetch } from './http'

export type RestoreResult = components['schemas']['RestoreResult']

/** The whole account as a zip: calendars with guests, reminders and tasks, categories, contacts. */
export async function downloadBackup(): Promise<Blob> {
  const res = await apiFetch('/api/backup', { headers: await authHeaders() })
  if (!res.ok) throw new Error(problemMessage(await res.json().catch(() => null), i18next.t('error.backup')))
  return res.blob()
}

/** Adds what the backup holds and the account doesn't; changes nothing that is there. */
export async function restoreBackup(file: Blob): Promise<RestoreResult> {
  const res = await apiFetch('/api/backup/restore', {
    method: 'POST',
    headers: { ...(await authHeaders()), 'Content-Type': 'application/zip' },
    body: file,
  })
  if (!res.ok) throw new Error(problemMessage(await res.json().catch(() => null), i18next.t('error.restore')))
  return res.json()
}
