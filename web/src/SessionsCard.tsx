import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { listSessions, revokeAllSessions, revokeOtherSessions, revokeSession } from './api/sessions'
import ConfirmDialog from './components/ConfirmDialog'
import { describeDevice } from './lib/devices'
import { formatDateMedium, formatRelative } from './lib/dates'

/**
 * Every browser and app signed in to this account, with a way to end any of them. Signing a
 * session out takes effect immediately — its refresh token and the access tokens it already
 * holds stop working on the next request.
 */
export default function SessionsCard({ onSignedOutEverywhere }: { onSignedOutEverywhere: () => void }) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const { data: sessions = [], isLoading } = useQuery({ queryKey: ['sessions'], queryFn: listSessions })
  const [confirmAll, setConfirmAll] = useState(false)
  const [notice, setNotice] = useState<{ ok: boolean; text: string } | null>(null)

  const refresh = () => queryClient.invalidateQueries({ queryKey: ['sessions'] })
  const fail = (e: Error) => setNotice({ ok: false, text: e.message })
  const revokeOne = useMutation({ mutationFn: revokeSession, onSuccess: refresh, onError: fail })
  const revokeOthers = useMutation({
    mutationFn: revokeOtherSessions,
    onSuccess: (count) => {
      setNotice({ ok: true, text: t('sessions.signedOutOthers', { count }) })
      refresh()
    },
    onError: fail,
  })
  const revokeAll = useMutation({ mutationFn: revokeAllSessions, onSuccess: onSignedOutEverywhere, onError: fail })

  const others = sessions.filter((s) => !s.current)

  return (
    <div className="settings-card">
      <h2>{t('sessions.title')}</h2>
      <p className="settings-sub">
        {t('sessions.description')}
      </p>

      {isLoading ? (
        <p className="settings-note">{t('common.loading')}</p>
      ) : (
        <ul className="cal-list">
          {sessions.map((s) => (
            <li key={s.id} className="cal-item session-item">
              <div className="cal-item-body">
                <span className="cal-item-name">
                  {describeDevice(s.userAgent)}
                  {s.current && <span className="badge-soon">{t('sessions.thisDevice')}</span>}
                </span>
                <span className="session-meta">
                  {s.current ? t('sessions.activeNow') : t('sessions.active', { when: formatRelative(new Date(s.lastActiveAt)) })}
                  {' · '}{t('sessions.signedIn', { date: formatDateMedium(new Date(s.startedAt)) })}
                  {s.ipAddress ? ` · ${s.ipAddress}` : ''}
                </span>
              </div>
              {!s.current && (
                <button
                  type="button"
                  className="btn-ghost"
                  disabled={revokeOne.isPending}
                  onClick={() => revokeOne.mutate(s.id)}
                >
                  {t('sessions.signOut')}
                </button>
              )}
            </li>
          ))}
        </ul>
      )}

      <div className="modal-actions">
        <button
          type="button"
          className="btn-ghost"
          disabled={others.length === 0 || revokeOthers.isPending}
          onClick={() => revokeOthers.mutate()}
        >
          {t('sessions.signOutOthers')}
        </button>
        <span className="spacer" />
        <button type="button" className="btn-danger" onClick={() => setConfirmAll(true)}>
          {t('sessions.signOutEverywhere')}
        </button>
      </div>

      {notice && <p className={notice.ok ? 'mail-notice-ok' : 'error'}>{notice.text}</p>}

      {confirmAll && (
        <ConfirmDialog
          title={t('sessions.signOutEverywhere')}
          message={t('sessions.confirmEverywhere')}
          confirmLabel={t('sessions.signOutEverywhere')}
          onConfirm={() => {
            setConfirmAll(false)
            revokeAll.mutate()
          }}
          onClose={() => setConfirmAll(false)}
        />
      )}
    </div>
  )
}
