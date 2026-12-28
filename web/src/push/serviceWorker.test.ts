import { describe, expect, it } from 'vitest'
import source from '../../../public/sw.js?raw'

type Shown = { title: string; options: { body?: string; actions?: { action: string; title: string }[] } }

/** Runs the real worker with a stand-in for the browser around it, and hands it one event. */
async function deliver(type: 'push' | 'message', data: unknown, saved?: object): Promise<Shown> {
  const listeners: Record<string, (event: unknown) => void> = {}
  let shown: Shown | undefined
  const self = {
    addEventListener: (name: string, listener: (event: unknown) => void) => (listeners[name] = listener),
    registration: { showNotification: async (title: string, options: Shown['options']) => void (shown = { title, options }) },
  }
  const caches = { match: async () => (saved ? new Response(JSON.stringify(saved)) : undefined) }
  new Function('self', 'caches', source)(self, caches)
  let done: Promise<unknown> = Promise.resolve()
  listeners[type]({ data, waitUntil: (p: Promise<unknown>) => (done = p) })
  await done
  return shown!
}
const push = (payload: object) => ({ json: () => payload, text: () => JSON.stringify(payload) })
const german = { reminder: 'Erinnerung', snooze: 'In {minutes} Min. erneut', dismiss: 'Schließen' }

describe('service worker', () => {
  it('has English buttons until the app has left others', async () => {
    const { title, options } = await deliver('push', push({ title: 'Reminder: Dentist', body: 'At 10', snoozeToken: 'x' }))
    expect(title).toBe('Reminder: Dentist')
    expect(options.body).toBe('At 10')
    expect(options.actions?.map((a) => a.title)).toEqual(['Snooze 10 min', 'Dismiss'])
  })

  it('takes the buttons from the picked language, for a push and for a reminder the page shows', async () => {
    const pushed = await deliver('push', push({ snoozeToken: 'x' }), german)
    expect(pushed.title).toBe('Erinnerung')
    expect(pushed.options.actions?.map((a) => a.title)).toEqual(['In 10 Min. erneut', 'Schließen'])
    const polled = await deliver('message', { type: 'show-reminder', title: 'Zahnarzt', options: {}, snoozeToken: 'x' }, german)
    expect(polled.title).toBe('Zahnarzt')
    expect(polled.options.actions?.map((a) => a.action)).toEqual(['snooze', 'dismiss'])
  })

  it('has no buttons without a token to snooze with', async () => {
    expect((await deliver('push', push({ title: 'x' }))).options.actions).toBeUndefined()
  })
})
