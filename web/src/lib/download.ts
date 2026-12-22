/** Saves an .ics export through the browser's download. */
export function downloadIcs(blob: Blob, name = 'calendarit.ics'): void {
  downloadFile(blob, name)
}

export function downloadFile(blob: Blob, name: string): void {
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = name
  a.click()
  URL.revokeObjectURL(url)
}

export const backupFileName = (now = new Date()) =>
  `24seven-backup-${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}.zip`
