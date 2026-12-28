/* 24seven service worker — shows reminder notifications pushed by the backend.
 *
 * The backend sends a JSON payload { title, body, url, tag, snoozeToken }. We show it as a
 * notification; clicking focuses an already-open 24seven tab (or opens one) at `url`. With a
 * snoozeToken it gets Snooze / Dismiss buttons: Snooze posts the token back, and the server shows
 * the reminder again in 10 minutes (this worker has no sign-in, and can't keep a timer running).
 * Served from the site root so its scope covers the whole app. */

const SNOOZE_MINUTES = 10

/** The words on a notification, in the language picked in the app, which leaves them in this cache
 *  (src/i18n/index.ts). English until it has. */
async function texts() {
  const english = { reminder: 'Reminder', snooze: 'Snooze {minutes} min', dismiss: 'Dismiss' }
  try {
    const saved = await caches.match('/notification-texts', { cacheName: 'calendarit-texts' })
    return saved ? { ...english, ...(await saved.json()) } : english
  } catch {
    return english
  }
}

/** Notification options for a reminder: its buttons, and the token Snooze needs. */
function reminderOptions(options, snoozeToken, words) {
  if (!snoozeToken) return options
  return {
    ...options,
    data: { ...options.data, snoozeToken },
    actions: [
      { action: 'snooze', title: words.snooze.replace('{minutes}', SNOOZE_MINUTES) },
      { action: 'dismiss', title: words.dismiss },
    ],
  }
}

// The page shows its own polled reminders through here too, so they get the same buttons.
self.addEventListener('message', (event) => {
  const msg = event.data
  if (!msg || msg.type !== 'show-reminder') return
  event.waitUntil(
    texts().then((words) =>
      self.registration.showNotification(msg.title, reminderOptions(msg.options || {}, msg.snoozeToken, words)),
    ),
  )
})

self.addEventListener('push', (event) => {
  let payload = {}
  try {
    payload = event.data ? event.data.json() : {}
  } catch {
    payload = { body: event.data ? event.data.text() : '' }
  }

  const options = {
    body: payload.body || '',
    tag: payload.tag || undefined,
    // Reminders shouldn't silently vanish before the user glances at them.
    requireInteraction: false,
    data: { url: payload.url || '/' },
  }
  event.waitUntil(
    texts().then((words) =>
      self.registration.showNotification(payload.title || words.reminder, reminderOptions(options, payload.snoozeToken, words)),
    ),
  )
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  if (event.action === 'dismiss') return
  if (event.action === 'snooze') {
    const token = event.notification.data && event.notification.data.snoozeToken
    if (!token) return
    event.waitUntil(
      fetch('/api/reminders/snooze', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token, minutes: SNOOZE_MINUTES }),
      }).catch(() => {}),
    )
    return
  }
  const url = (event.notification.data && event.notification.data.url) || '/'
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
      for (const client of clients) {
        if ('focus' in client) return client.focus()
      }
      return self.clients.openWindow(url)
    }),
  )
})
