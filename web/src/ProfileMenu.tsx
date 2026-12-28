import { useTranslation } from 'react-i18next'
import { useEffect, useState } from 'react'
import { LanguagePicker } from './components/LanguagePicker'

/**
 * Avatar button in the top-left that opens the account menu (Settings, Log out).
 * Falls back to the email's initial on a gradient when there's no picture.
 */
export default function ProfileMenu({
  email,
  avatarUrl,
  pendingAccounts = 0,
  onOpenSettings,
  onOpenContacts,
  onLogout,
}: {
  email?: string | null
  avatarUrl?: string | null
  /** For the admin: accounts waiting for activation (a badge, and a hint on Settings). */
  pendingAccounts?: number
  onOpenSettings: () => void
  onOpenContacts?: () => void
  onLogout: () => void
}) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const initial = (email?.trim()?.[0] ?? '?').toUpperCase()

  useEffect(() => {
    if (!open) return
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && setOpen(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open])

  return (
    <div className="profile">
      <button
        className="avatar-btn"
        onClick={() => setOpen((o) => !o)}
        aria-label={pendingAccounts > 0 ? t('menu.accountWaiting', { count: pendingAccounts }) : t('menu.account')}
        aria-haspopup="menu"
        aria-expanded={open}
      >
        {avatarUrl ? <img src={avatarUrl} alt="" /> : <span className="avatar-fallback">{initial}</span>}
      </button>
      {pendingAccounts > 0 && (
        <span className="profile-badge" aria-hidden="true">
          {pendingAccounts > 9 ? '9+' : pendingAccounts}
        </span>
      )}

      {open && (
        <>
          <div className="menu-backdrop" onMouseDown={() => setOpen(false)} />
          <div className="profile-menu" role="menu">
            {email && <div className="profile-menu-email">{email}</div>}
            {onOpenContacts && (
              <button className="ctx-item" role="menuitem" onClick={() => { setOpen(false); onOpenContacts() }}>
                {t('sidebar.contacts')}
              </button>
            )}
            <button className="ctx-item" role="menuitem" onClick={() => { setOpen(false); onOpenSettings() }}>
              {t('menu.settings')}
              {pendingAccounts > 0 && (
                <span className="profile-menu-hint">
                  {t('menu.waiting', { count: pendingAccounts })}
                </span>
              )}
            </button>
            <button className="ctx-item" role="menuitem" onClick={() => { setOpen(false); onLogout() }}>
              {t('menu.logOut')}
            </button>
            <LanguagePicker compact />
          </div>
        </>
      )}
    </div>
  )
}
