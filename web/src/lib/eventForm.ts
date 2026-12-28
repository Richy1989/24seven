import i18next from 'i18next'
import { dateLocale } from '../i18n'
// What the quick create form and the full editor share: the repeat presets (named after the
// event's own start), reminder wording, and the reminders a new event starts with.

import { weekdayLabel, weekdayOf } from './rrule'

export type ReminderValue = { minutesBefore: number; channel: string }

/** Repeat presets as written to the API. The full editor recognizes these rules as presets. */
export const REPEAT_RULES = {
  none: '',
  daily: 'FREQ=DAILY',
  weekdays: 'FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR',
  weekly: 'FREQ=WEEKLY',
  monthly: 'FREQ=MONTHLY',
  yearly: 'FREQ=YEARLY',
} as const

export type RepeatPreset = keyof typeof REPEAT_RULES

/** The presets with labels that name the start's own day ("Weekly on Wednesday"). */
export function repeatPresets(start: Date): { preset: RepeatPreset; rule: string; label: string }[] {
  const weekday = weekdayLabel(weekdayOf(start), 'long')
  const { t } = i18next
  const date = start.toLocaleDateString(dateLocale(), { day: 'numeric', month: 'long' })
  return [
    { preset: 'none', rule: REPEAT_RULES.none, label: t('repeat.preset.none') },
    { preset: 'daily', rule: REPEAT_RULES.daily, label: t('repeat.preset.daily') },
    { preset: 'weekdays', rule: REPEAT_RULES.weekdays, label: t('repeat.preset.weekdays') },
    { preset: 'weekly', rule: REPEAT_RULES.weekly, label: t('repeat.preset.weekly', { weekday }) },
    { preset: 'monthly', rule: REPEAT_RULES.monthly, label: t('repeat.preset.monthly', { day: start.getDate() }) },
    { preset: 'yearly', rule: REPEAT_RULES.yearly, label: t('repeat.preset.yearly', { date }) },
  ]
}

/** "15 minutes before", or with `short` "15 min before". */
function reminderOffset(minutes: number, short: boolean): string {
  const { t } = i18next
  if (minutes === 0) return short ? t('reminder.atStartShort') : t('reminder.atStart')
  if (minutes % 10080 === 0) return t('reminder.weeks', { count: minutes / 10080 })
  if (minutes % 1440 === 0) return t('reminder.days', { count: minutes / 1440 })
  if (minutes % 60 === 0) return t('reminder.hours', { count: minutes / 60 })
  return short ? t('reminder.minutesShort', { minutes }) : t('reminder.minutes', { count: minutes })
}

/** The offsets offered; the labels are read when shown, in the language of that moment. */
export const REMINDER_OFFSETS = [0, 5, 10, 15, 30, 60, 120, 1440, 10080].map((value) => ({
  value,
  get label() {
    return reminderOffset(value, false)
  },
  get short() {
    return reminderOffset(value, true)
  },
}))

export const channelLabel = (channel: string) => i18next.t(channel === 'WebPush' ? 'reminder.notification' : 'reminder.email')

/** "15 min before · Notification". */
export function describeReminder(r: ReminderValue): string {
  return `${reminderOffset(r.minutesBefore, true)} · ${channelLabel(r.channel)}`
}

/** The reminders a new event in `calendar` starts with: the calendar's defaults for a timed
 *  event, none for an all-day one (a minutes-before-midnight reminder isn't what anyone means). */
export function defaultRemindersFor(
  calendar: { defaultReminders?: { minutesBefore: number | string; channel: string }[] | null } | undefined,
  allDay: boolean,
): ReminderValue[] {
  if (allDay || !calendar?.defaultReminders) return []
  return calendar.defaultReminders.map((r) => ({ minutesBefore: Number(r.minutesBefore), channel: r.channel }))
}

export const sameReminders = (a: ReminderValue[], b: ReminderValue[]) =>
  a.length === b.length && a.every((r, i) => r.minutesBefore === b[i].minutesBefore && r.channel === b[i].channel)
