import { useTranslation } from 'react-i18next'
import { dateLocale } from '../i18n'
import { useEffect, useState } from 'react'
import { dayKey, sameDay, startOfToday } from '../lib/dates'
import { useFirstDay, type FirstDay } from '../weekStart'

/** "Mo", "Tu", … from the day the user starts their week on. */
const weekdayLabels = (firstDay: FirstDay) =>
  Array.from({ length: 7 }, (_, i) =>
    // 7 Jan 2024 was a Sunday.
    new Date(2024, 0, 7 + firstDay + i).toLocaleDateString(dateLocale(), { weekday: 'short' }).slice(0, 2),
  )

/** First day (local midnight) of the 6-week grid covering `month`, starting on `firstDay`. */
function gridStart(month: Date, firstDay: FirstDay): Date {
  const first = new Date(month.getFullYear(), month.getMonth(), 1)
  const offset = (first.getDay() - firstDay + 7) % 7 // days back to the start of that week
  first.setDate(first.getDate() - offset)
  first.setHours(0, 0, 0, 0)
  return first
}

/**
 * A self-contained month grid: pick a day, page months with the arrows. Purely presentational
 * — it holds only which month is on screen; the chosen date lives with the parent. Reused by
 * the date-time picker and available to anything else that needs an inline calendar.
 */
export default function MonthCalendar({
  selected,
  onSelect,
  dayDots,
  onRangeChange,
}: {
  selected: Date
  onSelect: (day: Date) => void
  /** Up to three colors to mark a day with — the appointments on it. */
  dayDots?: (day: Date) => string[]
  /** Told the days the grid shows ([from, to)), whenever it pages to another month. */
  onRangeChange?: (from: Date, to: Date) => void
}) {
  const { t } = useTranslation()
  const [month, setMonth] = useState(() => new Date(selected.getFullYear(), selected.getMonth(), 1))
  const today = startOfToday()
  const firstDay = useFirstDay()
  const start = gridStart(month, firstDay)
  const days = Array.from({ length: 42 }, (_, i) => {
    const d = new Date(start)
    d.setDate(start.getDate() + i)
    return d
  })
  const startKey = dayKey(start)
  useEffect(() => {
    if (!onRangeChange) return
    const from = new Date(`${startKey}T00:00:00`)
    const to = new Date(from)
    to.setDate(from.getDate() + 42)
    onRangeChange(from, to)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [startKey])

  const monthLabel = month.toLocaleDateString(dateLocale(), { month: 'long', year: 'numeric' })
  const step = (delta: number) => setMonth((m) => new Date(m.getFullYear(), m.getMonth() + delta, 1))

  return (
    <div className="mcal">
      <div className="mcal-head">
        <button type="button" className="mcal-nav" onClick={() => step(-1)} aria-label={t('picker.previousMonth')}>
          ‹
        </button>
        <span className="mcal-title">{monthLabel}</span>
        <button type="button" className="mcal-nav" onClick={() => step(1)} aria-label={t('picker.nextMonth')}>
          ›
        </button>
      </div>

      <div className="mcal-grid mcal-weekdays" aria-hidden="true">
        {weekdayLabels(firstDay).map((w) => (
          <span key={w} className="mcal-weekday">
            {w}
          </span>
        ))}
      </div>

      <div className="mcal-grid">
        {days.map((d) => {
          const inMonth = d.getMonth() === month.getMonth()
          const cls =
            'mcal-day' +
            (inMonth ? '' : ' is-muted') +
            (sameDay(d, selected) ? ' is-selected' : '') +
            (sameDay(d, today) ? ' is-today' : '')
          return (
            <button key={dayKey(d)} type="button" className={cls} onClick={() => onSelect(d)}>
              {d.getDate()}
              {dayDots && (
                <span className="mcal-dots" aria-hidden="true">
                  {dayDots(d).map((color) => (
                    <i key={color} style={{ background: color }} />
                  ))}
                </span>
              )}
            </button>
          )
        })}
      </div>
    </div>
  )
}
