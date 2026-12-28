package org.hyperstarit.twentyfourseven.briefing

import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import org.hyperstarit.twentyfourseven.calendar.Occurrence
import org.hyperstarit.twentyfourseven.calendar.Recurrence
import org.hyperstarit.twentyfourseven.data.db.TaskData
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class BriefingPlannerTest {
    private val berlin = ZoneId.of("Europe/Berlin")
    private val today = LocalDate.of(2026, 12, 1)
    private fun ms(iso: String) = Instant.parse(iso).toEpochMilli()
    private val sixThirty = LocalTime.of(6, 30)

    private fun occurrence(title: String, start: Long, allDay: Boolean, status: String? = null) = Occurrence(
        key = title, eventId = title, seriesId = null, recurrenceId = null, accountId = "a", calendarId = "cal", calendarName = "P",
        title = title, location = null, description = null, start = start, end = start, allDay = allDay, timeZone = "Europe/Berlin",
        color = null, recurrence = null, reminders = emptyList(), attendees = emptyList(), invitationStatus = status,
        organizerEmail = null, readOnly = false,
    )

    private fun task(title: String, due: Long?, allDay: Boolean, status: String = "NeedsAction") = TaskData(
        title, "a", "cal", title, null, due, allDay, null, status, null, null, null, 0, emptyList(), "1",
    )

    @Test
    fun build_SplitsAllDayFromTimed_DropsDeclined_AndTakesDueAndOverdueOpenTasks() {
        val b = BriefingPlanner.build(
            listOf(
                occurrence("Meeting", ms("2026-12-01T13:00:00Z"), false),
                occurrence("Standup", ms("2026-12-01T08:00:00Z"), false),
                occurrence("Anna's birthday", Recurrence.dayMillis(today), true),
                occurrence("Declined", ms("2026-12-01T10:00:00Z"), false, status = "Declined"),
            ),
            listOf(
                task("Overdue", Recurrence.dayMillis(today.minusDays(3)), true),
                task("Today", ms("2026-12-01T15:00:00Z"), false),
                task("Tomorrow", Recurrence.dayMillis(today.plusDays(1)), true),
                task("Done", Recurrence.dayMillis(today), true, status = "Completed"),
                task("Someday", null, false),
            ),
            today, berlin,
        )
        assertEquals(listOf("Anna's birthday"), b.allDay.map { it.title })
        assertEquals(listOf("Standup", "Meeting"), b.appointments.map { it.title })
        assertEquals(listOf("Overdue", "Today"), b.tasks.map { it.title })
        assertEquals("Anna's birthday · 2 appointments · 2 tasks", b.summary())
    }

    @Test
    fun build_NothingOn_IsEmpty() {
        assertTrue(BriefingPlanner.build(emptyList(), emptyList(), today, berlin).isEmpty)
    }

    @Test
    fun nextAt_Today_UnlessShownOrLongPast_ThenTomorrow() {
        // 05:00 Berlin: today at 06:30.
        assertEquals(ms("2026-12-01T05:30:00Z"), BriefingPlanner.nextAt(ms("2026-12-01T04:00:00Z"), sixThirty, null, berlin))
        // Already shown today: tomorrow.
        assertEquals(ms("2026-12-02T05:30:00Z"), BriefingPlanner.nextAt(ms("2026-12-01T04:00:00Z"), sixThirty, today, berlin))
        // Missed by 20 minutes (the phone was off): at once.
        val late = ms("2026-12-01T05:50:00Z")
        assertEquals(late + 1_000, BriefingPlanner.nextAt(late, sixThirty, null, berlin))
        // Turned on in the afternoon: tomorrow, not now.
        assertEquals(ms("2026-12-02T05:30:00Z"), BriefingPlanner.nextAt(ms("2026-12-01T13:00:00Z"), sixThirty, null, berlin))
    }
}
