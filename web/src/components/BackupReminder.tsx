import { useState } from 'react'
import { downloadBackup } from '../api/backup'
import { backupFileName, downloadFile } from '../lib/download'
import { isBackupDue, markBackedUp, snoozeBackupReminder } from '../lib/backupReminder'

/** A slim bar, every 30 days: save a backup of everything now (one click), or be asked again in a week. */
export default function BackupReminder({ userKey }: { userKey: string }) {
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
      <span>{failed ? 'The backup failed — try again, or from Settings → General.' : 'Time for a backup? Save all your calendars, tasks and contacts in one file.'}</span>
      <button type="button" className="btn-primary" onClick={exportNow} disabled={busy}>
        {busy ? 'Saving…' : 'Back up now'}
      </button>
      <button
        type="button"
        className="btn-ghost"
        onClick={() => {
          snoozeBackupReminder(userKey)
          setOpen(false)
        }}
      >
        Later
      </button>
    </div>
  )
}
