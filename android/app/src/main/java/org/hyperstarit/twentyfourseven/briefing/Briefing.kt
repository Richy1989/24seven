package org.hyperstarit.twentyfourseven.briefing

import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.flow.first
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.calendar.DateRange
import org.hyperstarit.twentyfourseven.calendar.Occurrence
import org.hyperstarit.twentyfourseven.calendar.Occurrences
import org.hyperstarit.twentyfourseven.calendar.Recurrence
import org.hyperstarit.twentyfourseven.calendar.byKey
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.TaskData
import org.hyperstarit.twentyfourseven.plural

/** What "Today's briefing" shows for [date]: the day's all-day and timed appointments, and the tasks due by then. */
data class Briefing(
    val date: LocalDate,
    val allDay: List<Occurrence>,
    val appointments: List<Occurrence>,
    /** Open tasks due today or before (overdue), earliest first. */
    val tasks: List<TaskData>,
) {
    val isEmpty get() = allDay.isEmpty() && appointments.isEmpty() && tasks.isEmpty()

    /** "Anna's birthday · 3 appointments · 2 tasks": the notification's one line. */
    fun summary(): String = buildList {
        allDay.firstOrNull()?.let { add(if (allDay.size > 1) "${it.title} +${allDay.size - 1}" else it.title) }
        if (appointments.isNotEmpty()) add(plural(R.plurals.appointments_count, appointments.size))
        if (tasks.isNotEmpty()) add(plural(R.plurals.tasks_count, tasks.size))
    }.joinToString(" · ")
}

object BriefingPlanner {
    private val OPEN = setOf("NeedsAction", "InProcess")

    /**
     * The briefing of [date] from what the day shows ([occurrences]: built for that date) — declined
     * invitations left out — and the open tasks due that day or overdue (a due date counts as its
     * date, a due time as its day in [zone]).
     */
    fun build(occurrences: List<Occurrence>, tasks: List<TaskData>, date: LocalDate, zone: ZoneId): Briefing {
        val shown = occurrences.filter { it.invitationStatus != "Declined" }
        return Briefing(
            date = date,
            allDay = shown.filter { it.allDay }.sortedWith(compareBy({ it.start }, { it.title.lowercase() })),
            appointments = shown.filter { !it.allDay }.sortedWith(compareBy({ it.start }, { it.title.lowercase() })),
            tasks = tasks.filter { t ->
                t.status in OPEN && t.due != null && !dueDate(t, zone)!!.isAfter(date)
            }.sortedWith(compareBy({ it.due }, { it.title.lowercase() })),
        )
    }

    fun dueDate(t: TaskData, zone: ZoneId): LocalDate? = t.due?.let {
        if (t.dueAllDay) Recurrence.dateOf(it) else Instant.ofEpochMilli(it).atZone(zone).toLocalDate()
    }

    /**
     * When the next briefing fires: today at [time] if that is still ahead (or passed less than
     * [MISSED_GRACE] ago — the phone was off) and today's hasn't been shown, else tomorrow at [time].
     */
    fun nextAt(now: Long, time: LocalTime, shown: LocalDate?, zone: ZoneId): Long {
        val today = Instant.ofEpochMilli(now).atZone(zone).toLocalDate()
        val todayAt = today.atTime(time).atZone(zone).toInstant().toEpochMilli()
        return when {
            shown != today && todayAt > now -> todayAt
            shown != today && now - todayAt < MISSED_GRACE -> now + 1_000
            else -> today.plusDays(1).atTime(time).atZone(zone).toInstant().toEpochMilli()
        }
    }

    const val MISSED_GRACE = 60 * 60_000L
}

/** Reads a day's briefing from the phone's copy: every account and calendar, hidden ones too (as reminders). */
@Singleton
class Briefings @Inject constructor(private val db: AppDatabase) {
    suspend fun of(date: LocalDate, zone: ZoneId = ZoneId.systemDefault()): Briefing {
        val occurrences = Occurrences.build(
            db.events().observeLive().first().map { it.data },
            db.events().observeLiveOverrides().first().map { it.data },
            db.calendars().observeAll().first().byKey(),
            db.categories().observeAll().first().byKey(),
            hiddenCalendars = emptySet(),
            range = DateRange(date, date.plusDays(1)),
            zone = zone,
        )
        return BriefingPlanner.build(occurrences, db.tasks().observeLive().first().map { it.data }, date, zone)
    }
}
