package org.hyperstarit.twentyfourseven.reminders

import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import org.hyperstarit.twentyfourseven.calendar.Occurrence
import org.hyperstarit.twentyfourseven.calendar.Recurrence
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.data.db.TaskData
import org.hyperstarit.twentyfourseven.data.db.scopedKey

/** One reminder to ring on this phone. */
data class PlannedReminder(
    /** Stable for the same reminder of the same occurrence (it keeps its alarm across reschedules). */
    val key: String,
    /** When it rings, epoch ms. */
    val at: Long,
    val kind: Kind,
    val accountId: String,
    /** The event (series) or task it is for. */
    val itemId: String,
    val title: String,
    /** When the thing itself begins or is due, epoch ms — for the notification's text. */
    val begins: Long,
    val allDay: Boolean,
    val location: String?,
) {
    enum class Kind { EVENT, TASK }
}

/** A task kept on screen ("Keep reminding me"), as [ReminderPlanner.planKept] finds it. */
data class KeptTask(
    /** Its notification's key: one per task, whatever its due. */
    val key: String,
    val accountId: String,
    val taskId: String,
    val title: String,
    /** When it is due, epoch ms (09:00 of a due date). */
    val due: Long,
    val allDay: Boolean,
    val dueDate: LocalDate,
    /** When it first shows: its earliest notification reminder, else its due — never before its due day. */
    val startsAt: Long,
    /** The zone its days are counted in. */
    val zone: ZoneId,
)

/**
 * Which reminders ring on this phone, and when — by the server's rules (ReminderDispatchJob,
 * ReminderOccurrences, TaskReminders):
 * - Only "notification" reminders (channel WebPush): email reminders are the server's to send.
 * - Timed: minutes before the occurrence's start. All-day: before midnight of its date in the
 *   event's own zone, else its calendar's, else this phone's (the server falls back to the zone of
 *   the calendar's other events, which on a phone is in practice the phone's).
 * - Tasks: open ones only; minutes before the due time, or before 09:00 of a due date, in the
 *   task's zone, else its calendar's, else this phone's.
 */
object ReminderPlanner {
    const val NOTIFICATION = "WebPush"

    fun plan(
        occurrences: List<Occurrence>,
        tasks: List<TaskData>,
        /** Keyed by [scopedKey]. */
        calendars: Map<String, CalendarEntity>,
        from: Long,
        to: Long,
        zone: ZoneId,
    ): List<PlannedReminder> {
        val result = ArrayList<PlannedReminder>()
        for (o in occurrences) {
            val begins = if (o.allDay) {
                Recurrence.dateOf(o.start).atStartOfDay(zoneOf(o.timeZone) ?: zoneOf(calendars[scopedKey(o.accountId, o.calendarId)]?.timeZone) ?: zone).toInstant().toEpochMilli()
            } else {
                o.start
            }
            for (r in o.reminders.filter { it.channel == NOTIFICATION }.distinctBy { it.minutesBefore }) {
                val at = begins - r.minutesBefore * 60_000L
                if (at in (from + 1)..to) {
                    result += PlannedReminder(
                        // An occurrence moved to another time is a new reminder, as on the server: it may have rung already.
                        key = "e:${o.seriesId ?: o.eventId}:${o.start}:${r.minutesBefore}",
                        at = at, kind = PlannedReminder.Kind.EVENT, accountId = o.accountId, itemId = o.seriesId ?: o.eventId,
                        title = o.title, begins = begins, allDay = o.allDay, location = o.location,
                    )
                }
            }
        }
        for (t in tasks) {
            if (t.status !in setOf("NeedsAction", "InProcess")) continue
            val due = t.due ?: continue
            val begins = if (t.dueAllDay) {
                Recurrence.dateOf(due).atTime(LocalTime.of(9, 0))
                    .atZone(zoneOf(t.timeZone) ?: zoneOf(calendars[scopedKey(t.accountId, t.calendarId)]?.timeZone) ?: zone).toInstant().toEpochMilli()
            } else {
                due
            }
            for (r in t.reminders.filter { it.channel == NOTIFICATION }.distinctBy { it.minutesBefore }) {
                val at = begins - r.minutesBefore * 60_000L
                if (at in (from + 1)..to) {
                    result += PlannedReminder(
                        // Keyed by the due as stored: a moved due is a new reminder, as on the server.
                        key = "t:${t.id}:$due:${r.minutesBefore}",
                        at = at, kind = PlannedReminder.Kind.TASK, accountId = t.accountId, itemId = t.id,
                        title = t.title, begins = begins, allDay = t.dueAllDay, location = null,
                    )
                }
            }
        }
        return result.sortedBy { it.at }
    }

    /**
     * The open, dated tasks marked "Keep reminding me" ([kept]: [scopedKey]s): each shows from its
     * due day on, every day, until done. Days count in the task's zone, else its calendar's, else
     * this phone's — as its reminders do.
     */
    fun planKept(tasks: List<TaskData>, kept: Set<String>, calendars: Map<String, CalendarEntity>, zone: ZoneId): List<KeptTask> =
        tasks.mapNotNull { t ->
            val due = t.due ?: return@mapNotNull null
            if (t.status !in OPEN || scopedKey(t.accountId, t.id) !in kept) return@mapNotNull null
            val z = zoneOf(t.timeZone) ?: zoneOf(calendars[scopedKey(t.accountId, t.calendarId)]?.timeZone) ?: zone
            val date = if (t.dueAllDay) Recurrence.dateOf(due) else Instant.ofEpochMilli(due).atZone(z).toLocalDate()
            val begins = if (t.dueAllDay) date.atTime(LocalTime.of(9, 0)).atZone(z).toInstant().toEpochMilli() else due
            val earliest = t.reminders.filter { it.channel == NOTIFICATION }.maxOfOrNull { it.minutesBefore }?.coerceAtLeast(0) ?: 0
            val dayStart = date.atStartOfDay(z).toInstant().toEpochMilli()
            KeptTask(
                key = "k:${t.accountId}:${t.id}", accountId = t.accountId, taskId = t.id, title = t.title, due = begins,
                allDay = t.dueAllDay, dueDate = date, startsAt = maxOf(begins - earliest * 60_000L, dayStart), zone = z,
            )
        }.sortedBy { it.startsAt }

    /**
     * When [k] is next on screen, at [notBefore] or later (now, or when a swipe or snooze ends): from
     * [KeptTask.startsAt] on its due day, from 09:00 on each day after — so a swipe late in the
     * evening brings it back in the morning, not in the night.
     */
    fun nextShow(k: KeptTask, notBefore: Long): Long {
        if (notBefore <= k.startsAt) return k.startsAt
        val day = Instant.ofEpochMilli(notBefore).atZone(k.zone).toLocalDate()
        if (!day.isAfter(k.dueDate)) return notBefore
        return maxOf(notBefore, day.atTime(LocalTime.of(9, 0)).atZone(k.zone).toInstant().toEpochMilli())
    }

    private val OPEN = setOf("NeedsAction", "InProcess")

    private fun zoneOf(id: String?): ZoneId? = id?.let { runCatching { ZoneId.of(it) }.getOrNull() }

}
