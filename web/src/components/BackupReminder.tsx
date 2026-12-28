import { useTranslation } from 'react-i18next'
import { useState } from 'react'
import { downloadBackup } from '../api/backup'
import { backupFileName, downloadFile } from '../lib/download'
import { isBackupDue, markBackedUp, snoozeBackupReminder } from '../lib/backupReminder'

/** A slim bar, every 30 days: save a backup of everything now (one click), or be asked again in a week. */
export default function BackupReminder({ userKey }: { userKey: string }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(() => isBackupDue(userKey))
  const [failed, setFailed] = useState(false)
  const [busy, setBusy] = useState(false)
  if (!open) return null

  const exportNow = async () => {
    setBusy(true)
    try {
      downloadFile(await downloadBackup(), backupFileName())
      markBackedUp(userKey)
      setOpen(false)
    } catch {
      setFailed(true)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="backup-bar" role="status">
      <span>{failed ? t('backup.failed') : t('backup.due')}</span>
      <button type="button" className="btn-primary" onClick={exportNow} disabled={busy}>
        {busy ? t('common.saving') : t('backup.now')}
      </button>
      <button
        type="button"
        className="btn-ghost"
        onClick={() => {
          snoozeBackupReminder(userKey)
          setOpen(false)
        }}
      >
        {t('backup.later')}
      </button>
    </div>
  )
}
