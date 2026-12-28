import i18next from 'i18next'
import { afterAll, beforeAll, describe, expect, it } from 'vitest'
import { describeReminder, repeatPresets } from '../lib/eventForm'
import { describeRule } from '../lib/rrule'
import de from './locales/de.json'

// Sentences that are put together from a rule: German orders and inflects their parts differently.
describe('German sentences', () => {
  beforeAll(async () => {
    i18next.addResourceBundle('de', 'translation', de)
    await i18next.changeLanguage('de')
  })
  afterAll(async () => {
    await i18next.changeLanguage('en')
  })

  const start = new Date(2026, 9, 13, 10) // a Tuesday, the second of October

  it('describes a repeat rule', () => {
    expect(describeRule('FREQ=DAILY', start)).toBe('Jeden Tag')
    expect(describeRule('FREQ=DAILY;INTERVAL=3;COUNT=10', start)).toBe('Alle 3 Tage · 10-mal')
    expect(describeRule('FREQ=DAILY;COUNT=1', start)).toBe('Jeden Tag · einmal')
    expect(describeRule('FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,TU,WE,TH,FR', start)).toBe('Alle 2 Wochen an Werktagen')
    expect(describeRule('FREQ=MONTHLY', start)).toBe('Jeden Monat am 13.')
    expect(describeRule('FREQ=MONTHLY;BYDAY=2TU', start)).toMatch(/^Jeden Monat am zweiten /)
    expect(describeRule('FREQ=YEARLY;BYMONTH=10;BYDAY=2TU', start)).toMatch(/^Jedes Jahr am zweiten .+ im /)
  })

  it('names presets and reminders', () => {
    expect(repeatPresets(start)[0].label).toBe('Keine Wiederholung')
    expect(describeReminder({ minutesBefore: 15, channel: 'WebPush' })).toBe('15 Min. vorher · Benachrichtigung')
    expect(describeReminder({ minutesBefore: 1440, channel: 'Email' })).toBe('1 Tag vorher · E-Mail')
  })
})
