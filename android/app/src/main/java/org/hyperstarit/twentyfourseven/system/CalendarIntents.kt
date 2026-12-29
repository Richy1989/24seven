package org.hyperstarit.twentyfourseven.system

import android.content.Intent
import android.net.Uri
import android.provider.CalendarContract
import android.provider.CalendarContract.Events
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import java.time.ZoneOffset
import org.hyperstarit.twentyfourseven.calendar.Recurrence

/** What another app asks a calendar app to do. */
sealed interface CalendarRequest {
    /** "Add to calendar": the editor, filled in; nothing is saved until the user does. */
    data class New(val draft: EventDraft) : CalendarRequest

    data class Day(val date: LocalDate) : CalendarRequest

    /** An appointment in Android's calendar, by its row there; [begin] is the occurrence meant. */
    data class Event(val rowId: Long, val begin: Long?) : CalendarRequest
}

/** An appointment as another app suggests it. The dates of an all-day one are both inclusive. */
data class EventDraft(
    val title: String,
    val location: String,
    val notes: String,
    val allDay: Boolean,
    /** Null when the app named no start. */
    val startDate: LocalDate?,
    val startTime: LocalTime?,
    val endDate: LocalDate?,
    val endTime: LocalTime?,
    val rule: String?,
)

/** Reads Android's standard calendar intents (CalendarContract). Any app can send them: nothing in them is trusted. */
object CalendarIntents {
    private const val DAY = 86_400_000L

    /** The dates the server takes. */
    private val YEARS = 1600..2199

    // The server's column widths.
    private const val MAX_TITLE = 500
    private const val MAX_NOTES = 8000
    private const val MAX_RULE = 1000

    /** Null for an intent that isn't one of them. */
    fun read(intent: Intent, zone: ZoneId): CalendarRequest? = when (intent.action) {
        // Some apps say "edit" for a new one; an existing one's row is not a list of events.
        Intent.ACTION_INSERT, Intent.ACTION_EDIT -> CalendarRequest.New(draft(intent, zone))
        Intent.ACTION_VIEW -> intent.data?.takeIf(::isCalendar)?.let { view(it, intent, zone) }
        else -> null
    }

    /** Whether [uri] names something in Android's calendar (and so is no calendar file). */
    fun isCalendar(uri: Uri): Boolean = uri.scheme == "content" && uri.host == CalendarContract.AUTHORITY

    private fun view(uri: Uri, intent: Intent, zone: ZoneId): CalendarRequest? {
        val number = uri.pathSegments.getOrNull(1)?.toLongOrNull()
        return when (uri.pathSegments.firstOrNull()) {
            "time" -> CalendarRequest.Day(number?.let { dateIn(it, zone) } ?: LocalDate.now(zone))
            "events" -> number?.let { CalendarRequest.Event(it, millis(intent, CalendarContract.EXTRA_EVENT_BEGIN_TIME)) }
            else -> null
        }
    }

    private fun draft(intent: Intent, zone: ZoneId): EventDraft {
        val allDay = intent.getBooleanExtra(CalendarContract.EXTRA_EVENT_ALL_DAY, false)
        val begin = millis(intent, CalendarContract.EXTRA_EVENT_BEGIN_TIME)?.takeIf { dateIn(it, zone) != null }
        val end = millis(intent, CalendarContract.EXTRA_EVENT_END_TIME)?.takeIf { begin != null && it >= begin && dateIn(it, zone) != null }
        fun text(key: String, max: Int) = intent.getStringExtra(key).orEmpty().take(max)
        val startDate = begin?.let { if (allDay) allDayDate(it, zone) else dateIn(it, zone) }
        return EventDraft(
            title = text(Events.TITLE, MAX_TITLE).replace(Regex("\\s*[\\r\\n]+\\s*"), " "),
            location = text(Events.EVENT_LOCATION, MAX_TITLE),
            notes = text(Events.DESCRIPTION, MAX_NOTES),
            allDay = allDay,
            startDate = startDate,
            startTime = if (allDay) null else begin?.let { timeIn(it, zone) },
            endDate = end?.let { if (allDay) lastDay(it, startDate!!, zone) else dateIn(it, zone) },
            endTime = if (allDay) null else end?.let { timeIn(it, zone) },
            rule = intent.getStringExtra(Events.RRULE)?.trim()?.removePrefix("RRULE:")
                ?.takeIf { it.length <= MAX_RULE && it.contains("FREQ=", ignoreCase = true) && it.none(Char::isISOControl) },
        )
    }

    private fun millis(intent: Intent, key: String): Long? = if (intent.hasExtra(key)) intent.getLongExtra(key, -1).takeIf { it != -1L } else null

    private fun dateIn(millis: Long, zone: ZoneId): LocalDate? =
        runCatching { Instant.ofEpochMilli(millis).atZone(zone).toLocalDate() }.getOrNull()?.takeIf { it.year in YEARS }

    private fun timeIn(millis: Long, zone: ZoneId): LocalTime = Instant.ofEpochMilli(millis).atZone(zone).toLocalTime().withSecond(0).withNano(0)

    /** All-day dates should come as midnight UTC, but many apps send their own midnight. */
    private fun allDayDate(millis: Long, zone: ZoneId): LocalDate =
        if (millis % DAY == 0L) Recurrence.dateOf(millis) else Instant.ofEpochMilli(millis).atZone(zone).toLocalDate()

    /** An end at midnight is the day after the last one; any other time is on the last day. */
    private fun lastDay(millis: Long, start: LocalDate, zone: ZoneId): LocalDate {
        val date = allDayDate(millis, zone)
        val midnight = millis % DAY == 0L || Instant.ofEpochMilli(millis).atZone(zone).toLocalTime() == LocalTime.MIDNIGHT
        return (if (midnight) date.minusDays(1) else date).coerceAtLeast(start)
    }

    /** The day an appointment in Android's calendar starts on. */
    fun dayOf(begin: Long, allDay: Boolean, zone: ZoneId): LocalDate? = dateIn(begin, if (allDay) ZoneOffset.UTC else zone)
}
