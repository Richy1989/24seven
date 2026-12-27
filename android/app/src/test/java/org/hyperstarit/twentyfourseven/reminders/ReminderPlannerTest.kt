package org.hyperstarit.twentyfourseven.reminders

import org.hyperstarit.twentyfourseven.calendar.byKey
import java.time.Instant
import java.time.ZoneId
import org.hyperstarit.twentyfourseven.calendar.Occurrence
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.data.db.Reminder
import org.hyperstarit.twentyfourseven.data.db.TaskData
import org.hyperstarit.twentyfourseven.data.db.scopedKey
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class ReminderPlannerTest {
    private fun ms(iso: String) = Instant.parse(iso).toEpochMilli()
    private val berlin = ZoneId.of("Europe/Berlin")
    private val calendars = listOf(CalendarEntity("cal", "a", "P", null, "America/New_York", null, emptyList(), false, 0, "1")).byKey()

    private fun occurrence(start: String, allDay: Boolean = false, zone: String? = "Europe/Berlin", reminders: List<Reminder>, series: String? = null, rid: Long? = null) = Occurrence(
        key = "k", eventId = "e", seriesId = series, recurrenceId = rid, accountId = "a", calendarId = "cal", calendarName = "P",
        title = "Dentist", location = "Main St", description = null, start = ms(start), end = ms(start), allDay = allDay,
        timeZone = zone, color = null, recurrence = null, reminders = reminders, attendees = emptyList(), invitationStatus = null,
        organizerEmail = null, readOnly = false,
    )

    private fun plan(o: List<Occurrence> = emptyList(), t: List<TaskData> = emptyList()) =
        ReminderPlanner.plan(o, t, calendars, ms("2026-11-01T00:00:00Z"), ms("2026-12-31T00:00:00Z"), berlin)

    @Test
    fun timed_RingsMinutesBefore_OnlyNotificationOnes() {
        val p = plan(listOf(occurrence("2026-11-26T13:00:00Z", reminders = listOf(Reminder(15, "WebPush"), Reminder(60, "Email")))))
        assertEquals(listOf(ms("2026-11-26T12:45:00Z")), p.map { it.at }) // email is the server's
    }

    @Test
    fun allDay_CountsFromMidnight_InItsOwnZone_ElseItsCalendars() {
        val own = plan(listOf(occurrence("2026-11-26T00:00:00Z", allDay = true, reminders = listOf(Reminder(0, "WebPush")))))
        assertEquals(ms("2026-11-25T23:00:00Z"), own.single().at) // midnight in Berlin
        val calendarZone = plan(listOf(occurrence("2026-11-26T00:00:00Z", allDay = true, zone = null, reminders = listOf(Reminder(0, "WebPush")))))
        assertEquals(ms("2026-11-26T05:00:00Z"), calendarZone.single().at) // midnight in New York
    }

    @Test
    fun tasks_RingBeforeTheirDue_DateOnesFromNine_AndNotWhenDone() {
        fun task(due: String, allDay: Boolean, status: String = "NeedsAction") = TaskData(
            "t", "a", "cal", "Taxes", null, ms(due), allDay, "Europe/Berlin", status, null, null, null, 0, listOf(Reminder(30, "WebPush")), "1",
        )
        assertEquals(ms("2026-11-26T07:30:00Z"), plan(t = listOf(task("2026-11-26T00:00:00Z", true))).single().at) // 09:00 Berlin − 30 min
        assertEquals(ms("2026-11-26T15:30:00Z"), plan(t = listOf(task("2026-11-26T16:00:00Z", false))).single().at)
        assertEquals(0, plan(t = listOf(task("2026-11-26T16:00:00Z", false, status = "Completed"))).size)
    }

    @Test
    fun keys_NameTheOccurrence_SoReschedulingKeepsThem() {
        val a = plan(listOf(occurrence("2026-11-26T13:00:00Z", reminders = listOf(Reminder(15, "WebPush")), series = "s", rid = 1L)))
        val again = plan(listOf(occurrence("2026-11-26T13:00:00Z", reminders = listOf(Reminder(15, "WebPush")), series = "s", rid = 1L)))
        assertEquals(a.single().key, again.single().key)
        // Moved to another time it is a new reminder: the first may have rung already.
        val moved = plan(listOf(occurrence("2026-11-26T14:00:00Z", reminders = listOf(Reminder(15, "WebPush")), series = "s", rid = 1L)))
        assertNotEquals(a.single().key, moved.single().key)
    }

    @Test
    fun outsideTheWindow_NothingIsPlanned() {
        assertEquals(0, plan(listOf(occurrence("2027-03-01T13:00:00Z", reminders = listOf(Reminder(15, "WebPush"))))).size)
    }

    private fun keptTask(due: String, allDay: Boolean, status: String = "NeedsAction", reminders: List<Reminder> = emptyList(), id: String = "t") = TaskData(
        id, "a", "cal", "Taxes", null, ms(due), allDay, "Europe/Berlin", status, null, "high", null, 0, reminders, "1",
    )

    @Test
    fun kept_OnlyMarkedOpenDatedTasks_FromTheEarliestReminder_NeverBeforeTheDueDay() {
        val marked = setOf(scopedKey("a", "t"))
        val plan = { t: TaskData -> ReminderPlanner.planKept(listOf(t), marked, calendars, berlin) }
        // A due date: from 09:00 Berlin; a reminder 2 h before moves it to 07:00.
        assertEquals(ms("2026-11-26T08:00:00Z"), plan(keptTask("2026-11-26T00:00:00Z", true)).single().startsAt)
        assertEquals(ms("2026-11-26T06:00:00Z"), plan(keptTask("2026-11-26T00:00:00Z", true, reminders = listOf(Reminder(120, "WebPush"), Reminder(600, "Email")))).single().startsAt)
        // A reminder the day before still starts it at the due day's midnight.
        assertEquals(ms("2026-11-25T23:00:00Z"), plan(keptTask("2026-11-26T15:00:00Z", false, reminders = listOf(Reminder(24 * 60, "WebPush")))).single().startsAt)
        assertEquals(0, plan(keptTask("2026-11-26T15:00:00Z", false, status = "Completed")).size)
        assertEquals(0, ReminderPlanner.planKept(listOf(keptTask("2026-11-26T15:00:00Z", false, id = "other")), marked, calendars, berlin).size)
        assertEquals(0, plan(keptTask("2026-11-26T15:00:00Z", false).copy(due = null)).size)
    }

    @Test
    fun kept_ComesBackOnItsDay_AndAfterwardsFromNineEachMorning() {
        val k = ReminderPlanner.planKept(listOf(keptTask("2026-11-26T15:00:00Z", false)), setOf(scopedKey("a", "t")), calendars, berlin).single()
        assertEquals(k.startsAt, ReminderPlanner.nextShow(k, ms("2026-11-20T10:00:00Z")))
        assertEquals(ms("2026-11-26T20:00:00Z"), ReminderPlanner.nextShow(k, ms("2026-11-26T20:00:00Z"))) // on the due day: whenever
        assertEquals(ms("2026-11-27T08:00:00Z"), ReminderPlanner.nextShow(k, ms("2026-11-26T23:20:00Z"))) // past midnight Berlin: at 09:00
        assertEquals(ms("2026-11-28T12:00:00Z"), ReminderPlanner.nextShow(k, ms("2026-11-28T12:00:00Z")))
    }
}
