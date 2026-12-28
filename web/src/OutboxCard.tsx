import i18next from 'i18next'
import { useTranslation } from 'react-i18next'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { discardOutbox, listOutbox, retryOutbox, type OutboxItemDto } from './api/mailAccount'
import { formatRelative } from './lib/dates'

const KIND_LABEL = {
  Invitation: 'outbox.kind.Invitation',
  Reply: 'outbox.kind.Reply',
  Reminder: 'outbox.kind.Reminder',
  PasswordReset: 'outbox.kind.PasswordReset',
} as const

/** What happened to a message, in a few words. */
function statusLine(m: OutboxItemDto): string {
  const { t } = i18next
  if (m.status === 'Sent') return m.sentAt ? t('outbox.sentWhen', { when: formatRelative(new Date(m.sentAt)) }) : t('outbox.sent')
  if (m.status === 'Failed') return t('outbox.notSent')
  if (Number(m.attempts) === 0) return t('common.sending')
  return m.nextAttemptAt ? t('outbox.retryingWhen', { when: formatRelative(new Date(m.nextAttemptAt)) }) : t('outbox.retrying')
}

/**
 * Mail goes out through the user's own account in the background, retrying while their mail
 * server is unreachable. This is where they can see that happening — and see, rather than guess,
 * why an invitation never arrived.
 */
export default function OutboxCard() {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const { data: items = [] } = useQuery({
    queryKey: ['outbox'],
    queryFn: listOutbox,
    // Queued mail usually leaves within seconds; keep the list honest while it's on screen.
    refetchInterval: 15_000,
  })
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['outbox'] })
  const retry = useMutation({ mutationFn: retryOutbox, onSettled: refresh })
  const discard = useMutation({ mutationFn: discardOutbox, onSettled: refresh })

  return (
    <div className="settings-card">
      <h2>{t('outbox.title')}</h2>
      <p className="settings-sub">
        {t('outbox.description')}
      </p>

      {items.length === 0 ? (
        <p className="settings-note">{t('outbox.empty')}</p>
      ) : (
        <ul className="cal-list">
          {items.map((m) => (
            <li key={m.id} className="cal-item session-item">
              <div className="cal-item-body">
                <span className="cal-item-name">
                  {m.subject || t('outbox.noSubject')}
                  <span className="badge-soon">{m.kind in KIND_LABEL ? t(KIND_LABEL[m.kind as keyof typeof KIND_LABEL]) : m.kind}</span>
                </span>
                <span className={'session-meta' + (m.status === 'Failed' ? ' outbox-failed' : '')}>
                  {t('outbox.to', { recipient: m.recipient, status: statusLine(m) })}
                  {m.lastError && m.status !== 'Sent' ? ` — ${m.lastError}` : ''}
                </span>
              </div>
              {m.canRetry && (
                <button type="button" className="btn-ghost" disabled={retry.isPending} onClick={() => retry.mutate(m.id)}>
                  {t('outbox.retry')}
                </button>
              )}
              {m.status !== 'Sent' && (
                <button type="button" className="btn-ghost" disabled={discard.isPending} onClick={() => discard.mutate(m.id)}>
                  {t('outbox.discard')}
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
