// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, describe, expect, it, vi } from 'vitest'
import EventModal, { type EventDraft } from './EventModal'

vi.mock('./push/webPush', () => ({ enableNotifications: vi.fn(async () => 'subscribed') }))
vi.mock('./push/localReminders', () => ({ startLocalReminderPoller: vi.fn() }))
vi.mock('./weekStart', () => ({ useFirstDay: () => 1 }))
vi.mock('./clock', () => ({ useHour12: () => false }))

const draft: EventDraft = {
  id: 'e1', calendarId: 'c1', title: 'Dentist', start: '2026-09-07T09:00', end: '2026-09-07T10:00', allDay: false,
  categoryId: null, location: '', description: '', recurrence: '', reminders: [], attendees: [], timeZone: 'Europe/Vienna', version: 'v7',
}

/** The editor as CalendarView shows it, with what it asks the server already answered. */
function show(props: Partial<React.ComponentProps<typeof EventModal>> = {}, mailAccount: unknown = null) {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
  client.setQueryData(['mail-account'], mailAccount)
  client.setQueryData(['categories'], [])
  const all = { draft, calendars: [{ id: 'c1', name: 'Personal' }], onSave: vi.fn(), onClose: vi.fn(), ...props }
  const ui = (p: typeof all) => (
    <QueryClientProvider client={client}>
      <EventModal {...p} />
    </QueryClientProvider>
  )
  const view = render(ui(all))
  return { ...all, update: (more: Partial<typeof all>) => view.rerender(ui({ ...all, ...more })) }
}

afterEach(cleanup)

describe('EventModal', () => {
  it('sends the version it was opened on with the save', () => {
    const { onSave } = show()
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ title: 'Dentist', version: 'v7' }))
  })

  it('keeps what was typed when the save fails, says why, and can try again', () => {
    const { onSave, onClose, update } = show()
    fireEvent.change(screen.getByLabelText('Title'), { target: { value: 'Dentist, moved' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    update({ saving: true })
    const pending = screen.getByRole('button', { name: 'Saving…' }) as HTMLButtonElement
    expect(pending.disabled).toBe(true)

    update({ saving: false, error: 'The server is away.' })
    expect(screen.getByRole('alert').textContent).toBe('The server is away.')
    expect((screen.getByLabelText('Title') as HTMLInputElement).value).toBe('Dentist, moved')
    expect(onClose).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(onSave).toHaveBeenCalledTimes(2)
  })

  it('adds a notification, not a mail nobody could send', () => {
    const { onSave } = show()
    fireEvent.click(screen.getByRole('button', { name: '+ Add reminder' }))
    expect(screen.queryByText(/Email reminders aren't sent yet/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ reminders: [{ minutesBefore: 15, channel: 'WebPush' }] }))
  })

  it('says when an email reminder has no account to go through', () => {
    const mail = { reminders: [{ minutesBefore: 15, channel: 'Email' }] }
    show({ draft: { ...draft, ...mail } })
    expect(screen.getByText(/Email reminders aren't sent yet/)).toBeTruthy()
    cleanup()
    show({ draft: { ...draft, ...mail } }, { address: 'me@example.com' })
    expect(screen.queryByText(/Email reminders aren't sent yet/)).toBeNull()
  })
})
