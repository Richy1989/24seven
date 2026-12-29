package org.hyperstarit.twentyfourseven.system

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.CalendarContract
import android.provider.CalendarContract.Events
import androidx.test.core.app.ApplicationProvider
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.ZoneId
import org.hyperstarit.twentyfourseven.calendar.Recurrence
import org.hyperstarit.twentyfourseven.calendar.RepeatRule
import org.hyperstarit.twentyfourseven.ui.editor.EventForm
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class CalendarIntentsTest {
    private val berlin = ZoneId.of("Europe/Berlin")
    private val newYork = ZoneId.of("America/New_York")
    private val day = LocalDate.of(2027, 1, 14)

    private fun at(text: String, zone: ZoneId = berlin) = LocalDateTime.parse(text).atZone(zone).toInstant().toEpochMilli()

    private fun insert(begin: Long? = null, end: Long? = null, allDay: Boolean = false) = Intent(Intent.ACTION_INSERT).setData(Events.CONTENT_URI).apply {
        begin?.let { putExtra(CalendarContract.EXTRA_EVENT_BEGIN_TIME, it) }
        end?.let { putExtra(CalendarContract.EXTRA_EVENT_END_TIME, it) }
        if (allDay) putExtra(CalendarContract.EXTRA_EVENT_ALL_DAY, true)
    }

    private fun draft(intent: Intent, zone: ZoneId = berlin) = (CalendarIntents.read(intent, zone) as CalendarRequest.New).draft

    @Test
    fun `an appointment from another app fills the form`() {
        val d = draft(
            insert(at("2027-01-14T19:30"), at("2027-01-14T22:00"))
                .putExtra(Events.TITLE, "Concert\nHall").putExtra(Events.EVENT_LOCATION, "Vienna").putExtra(Events.DESCRIPTION, "Row 4\nSeat 2")
                .putExtra(Events.RRULE, "FREQ=WEEKLY;COUNT=3"),
        )
        val form = EventForm(berlin).apply { startDate = d.startDate!!; startTime = d.startTime!!; suggest(d) }
        assertEquals("Concert Hall", form.title)
        assertEquals("Vienna", form.location)
        assertEquals("Row 4\nSeat 2", form.notes)
        assertEquals(at("2027-01-14T19:30"), form.start())
        assertEquals(at("2027-01-14T22:00"), form.end())
        assertEquals(RepeatRule(RepeatRule.Freq.WEEKLY, count = 3), form.repeat)
    }

    @Test
    fun `all-day dates are read from UTC midnight and from the phone's own`() {
        for (zone in listOf(berlin, newYork)) {
            val utc = draft(insert(Recurrence.dayMillis(day), Recurrence.dayMillis(day.plusDays(2)), allDay = true), zone)
            val own = draft(insert(at("2027-01-14T00:00", zone), at("2027-01-16T00:00", zone), allDay = true), zone)
            for (d in listOf(utc, own)) assertEquals(day to day.plusDays(1), d.startDate to d.endDate)
        }
        assertEquals(day, draft(insert(at("2027-01-14T09:00"), at("2027-01-14T10:00"), allDay = true)).endDate)
        val same = Recurrence.dayMillis(day)
        assertEquals(day, draft(insert(same, same, allDay = true)).endDate)
    }

    @Test
    fun `nonsense is left out`() {
        val far = draft(insert(Long.MAX_VALUE, Long.MAX_VALUE))
        assertNull(far.startDate)
        assertNull(far.endDate)
        assertNull(draft(insert(at("2027-01-14T10:00"), at("2027-01-14T09:00"))).endDate)
        assertNull(draft(insert().putExtra(Events.RRULE, "whenever")).rule)
        assertEquals(500, draft(insert().putExtra(Events.TITLE, "x".repeat(9000))).title.length)
        assertEquals("", draft(insert().putExtra(Events.TITLE, 5)).title)
    }

    @Test
    fun `a day and an appointment are told from a calendar file`() {
        fun view(uri: String) = CalendarIntents.read(Intent(Intent.ACTION_VIEW, Uri.parse(uri)).putExtra(CalendarContract.EXTRA_EVENT_BEGIN_TIME, 7L), berlin)
        assertEquals(CalendarRequest.Day(day), view("content://com.android.calendar/time/${at("2027-01-14T00:30")}"))
        assertEquals(CalendarRequest.Event(42, 7), view("content://com.android.calendar/events/42"))
        assertNull(view("content://com.android.calendar/events/x"))
        assertNull(view("content://some.files/time/1.ics"))
        assertNull(CalendarIntents.read(Intent(Intent.ACTION_MAIN), berlin))
    }

    @Test
    fun `Android offers the app for each of them`() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val time = Uri.parse("content://com.android.calendar/time/1")
        listOf(
            Intent(Intent.ACTION_INSERT).setType("vnd.android.cursor.dir/event"),
            Intent(Intent.ACTION_INSERT).setDataAndType(Events.CONTENT_URI, "vnd.android.cursor.dir/event"),
            Intent(Intent.ACTION_EDIT).setType("vnd.android.cursor.dir/event"),
            Intent(Intent.ACTION_VIEW).setDataAndType(Uri.parse("content://com.android.calendar/events/1"), "vnd.android.cursor.item/event"),
            Intent(Intent.ACTION_VIEW).setDataAndType(time, "time/epoch"),
            Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_APP_CALENDAR),
        ).forEach { intent ->
            val found = context.packageManager.queryIntentActivities(intent.setPackage(context.packageName).addCategory(Intent.CATEGORY_DEFAULT), 0)
            assertTrue("$intent", found.any { it.activityInfo.name.endsWith(".MainActivity") })
        }
    }

    @Test
    fun `an appointment without times keeps the form's own`() {
        val d = draft(insert().putExtra(Events.TITLE, "Call"))
        val form = EventForm(berlin).apply { startDate = day; startTime = LocalTime.of(9, 0); endDate = day; endTime = LocalTime.of(10, 0); suggest(d) }
        assertEquals(at("2027-01-14T10:00"), form.end())
    }
}
