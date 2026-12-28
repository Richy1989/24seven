import { Trans, useTranslation } from 'react-i18next'
import { dateLocale } from './i18n'
import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  activateUser, createResetLink, deleteUser, listUsers, setUserAdmin, setUserDisabled, type UserAccount,
} from './api/admin'
import ConfirmDialog from './components/ConfirmDialog'
import { formatRelative } from './lib/dates'

type Filter = 'all' | 'waiting' | 'disabled'

/** What a confirmation dialog is about to do. */
type Pending = { title: string; message: string; label: string; run: () => Promise<void> }

/**
 * The admin's user page: every account on the server, with what can be done to it. The admin's own
 * row offers nothing that would lock them out (the server refuses it too).
 */
export default function UsersSection() {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const { data: users = [], isLoading, error: loadError } = useQuery({ queryKey: ['admin-users'], queryFn: listUsers })
  const [filter, setFilter] = useState<Filter>('all') // waiting accounts are listed first anyway
  const [confirm, setConfirm] = useState<Pending | null>(null)
  const [resetLink, setResetLink] = useState<{ email: string; link: string } | null>(null)
  const [copied, setCopied] = useState(false)

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ['admin-users'] })
    void queryClient.invalidateQueries({ queryKey: ['profile'] }) // the badge's count of waiting accounts
  }
  const action = useMutation({ mutationFn: (run: () => Promise<void>) => run(), onSuccess: refresh })
  const reset = useMutation({
    mutationFn: (u: UserAccount) => createResetLink(u.id).then((link) => ({ email: u.email, link })),
    onSuccess: (r) => {
      setCopied(false)
      setResetLink(r)
    },
  })

  const waiting = users.filter((u) => !u.active).length
  const disabled = users.filter((u) => u.disabled).length
  const shown = users.filter((u) => (filter === 'waiting' ? !u.active : filter === 'disabled' ? u.disabled : true))
  const busy = action.isPending || reset.isPending
  const error = action.error ?? reset.error ?? loadError

  return (
    <div className="settings-card">
      <h2>{t('settings.nav.users')}</h2>
      <p className="settings-sub">
        {t('users.description')}
      </p>

      <div className="segmented users-filter" role="tablist">
        {(
          [
            ['all', t('users.filter.all', { total: users.length })],
            ['waiting', t('users.filter.waiting', { total: waiting })],
            ['disabled', t('users.filter.disabled', { total: disabled })],
          ] as const
        ).map(([key, label]) => (
          <button
            key={key}
            type="button"
            role="tab"
            aria-selected={filter === key}
            className={filter === key ? 'active' : ''}
            onClick={() => setFilter(key)}
          >
            {label}
          </button>
        ))}
      </div>

      {!isLoading && shown.length === 0 && (
        <p className="field-hint">{t(`users.none.${filter}`)}</p>
      )}

      <ul className="users-list">
        {shown.map((u) => (
          <li key={u.id} className="users-row">
            <div className="users-main">
              <span className="users-email">{u.email}</span>
              <span className="users-badges">
                {u.isYou && <span className="users-badge">{t('users.you')}</span>}
                {u.isAdmin && <span className="users-badge users-badge-admin">{t('users.admin')}</span>}
                {!u.active && <span className="users-badge users-badge-waiting">{t('users.waiting')}</span>}
                {u.disabled && <span className="users-badge users-badge-disabled">{t('users.disabled')}</span>}
              </span>
              <span className="field-hint">
                {u.createdAt ? t('users.signedUp', { date: new Date(u.createdAt).toLocaleDateString(dateLocale()) }) : t('users.signedUpUnknown')}
                {' · '}
                {u.lastActiveAt ? t('users.active', { when: formatRelative(new Date(u.lastActiveAt)) }) : t('users.notActive')}
              </span>
            </div>
            <div className="users-actions">
              {!u.active && (
                <button type="button" className="btn-primary" disabled={busy} onClick={() => action.mutate(() => activateUser(u.id))}>
                  {t('users.activate')}
                </button>
              )}
              {u.active && (
                <button type="button" className="btn-ghost" disabled={busy} onClick={() => reset.mutate(u)}>
                  {t('users.createResetLink')}
                </button>
              )}
              {!u.isYou && u.active && !u.disabled && (
                <button
                  type="button"
                  className="btn-ghost"
                  disabled={busy}
                  onClick={() =>
                    u.isAdmin
                      ? setConfirm({
                          title: t('users.removeAdminTitle'),
                          message: t('users.removeAdminText', { email: u.email }),
                          label: t('users.removeAdmin'),
                          run: () => setUserAdmin(u.id, false),
                        })
                      : setConfirm({
                          title: t('users.makeAdmin'),
                          message: t('users.makeAdminText', { email: u.email }),
                          label: t('users.makeAdmin'),
                          run: () => setUserAdmin(u.id, true),
                        })
                  }
                >
                  {u.isAdmin ? t('users.removeAdmin') : t('users.makeAdmin')}
                </button>
              )}
              {!u.isYou && u.active && (
                <button
                  type="button"
                  className="btn-ghost"
                  disabled={busy}
                  onClick={() =>
                    u.disabled
                      ? action.mutate(() => setUserDisabled(u.id, false))
                      : setConfirm({
                          title: t('users.disableTitle'),
                          message: t('users.disableText', { email: u.email }),
                          label: t('users.disable'),
                          run: () => setUserDisabled(u.id, true),
                        })
                  }
                >
                  {u.disabled ? t('users.enable') : t('users.disable')}
                </button>
              )}
              {!u.isYou && (
                <button
                  type="button"
                  className="btn-ghost users-delete"
                  disabled={busy}
                  onClick={() =>
                    setConfirm({
                      title: t('users.deleteTitle'),
                      message: u.active
                        ? t('users.deleteText', { email: u.email })
                        : t('users.removeText', { email: u.email }),
                      label: u.active ? t('users.deleteTitle') : t('common.remove'),
                      run: () => deleteUser(u.id),
                    })
                  }
                >
                  {u.active ? t('common.delete') : t('common.remove')}
                </button>
              )}
            </div>
          </li>
        ))}
      </ul>

      {resetLink && (
        <div className="users-reset">
          <p className="field-hint">
            <Trans i18nKey="users.resetHint" values={{ email: resetLink.email }} components={{ b: <b /> }} />
          </p>
          <div className="users-reset-row">
            <input readOnly value={resetLink.link} onFocus={(e) => e.currentTarget.select()} aria-label={t('users.resetLabel')} />
            <button
              type="button"
              className="btn-ghost"
              onClick={() => {
                void navigator.clipboard?.writeText(resetLink.link).then(() => setCopied(true))
              }}
            >
              {copied ? t('common.copied') : t('common.copy')}
            </button>
            <button type="button" className="btn-ghost" onClick={() => setResetLink(null)}>
              {t('common.done')}
            </button>
          </div>
        </div>
      )}

      {error && <p className="error">{(error as Error).message}</p>}

      {confirm && (
        <ConfirmDialog
          title={confirm.title}
          message={confirm.message}
          confirmLabel={confirm.label}
          onClose={() => setConfirm(null)}
          onConfirm={() => {
            const run = confirm.run
            setConfirm(null)
            action.mutate(run)
          }}
        />
      )}
    </div>
  )
}
