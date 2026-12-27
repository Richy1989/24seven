package org.hyperstarit.twentyfourseven.importing

import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import java.time.Clock
import java.time.ZoneId
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.hyperstarit.twentyfourseven.data.db.AccountKind
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.sync.LocalChanges
import org.hyperstarit.twentyfourseven.sync.Ops
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class IcsImportTest {
    private val berlin = ZoneId.of("Europe/Berlin")
    private lateinit var db: AppDatabase
    private lateinit var changes: LocalChanges

    private val file = """
        BEGIN:VCALENDAR
        VERSION:2.0
        METHOD:REQUEST
        BEGIN:VEVENT
        UID:series@x
        SUMMARY:Standup
        DTSTART;TZID=Europe/Berlin:20261207T090000
        DTEND;TZID=Europe/Berlin:20261207T091500
        RRULE:FREQ=WEEKLY;COUNT=5
        EXDATE;TZID=Europe/Berlin:20261214T090000
        ORGANIZER:mailto:boss@example.com
        ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com
        BEGIN:VALARM
        ACTION:DISPLAY
        TRIGGER:-PT10M
        END:VALARM
        END:VEVENT
        BEGIN:VEVENT
        UID:series@x
        RECURRENCE-ID;TZID=Europe/Berlin:20261221T090000
        SUMMARY:Standup (late)
        DTSTART;TZID=Europe/Berlin:20261221T100000
        DTEND;TZID=Europe/Berlin:20261221T101500
        END:VEVENT
        BEGIN:VEVENT
        UID:holiday@x
        SUMMARY:Holiday
        DTSTART;VALUE=DATE:20261224
        DTEND;VALUE=DATE:20261227
        END:VEVENT
        BEGIN:VEVENT
        UID:gone@x
        STATUS:CANCELLED
        SUMMARY:Called off
        DTSTART:20261201T100000Z
        END:VEVENT
        BEGIN:VTODO
        UID:parent@x
        SUMMARY:Pack
        DUE;VALUE=DATE:20261223
        END:VTODO
        BEGIN:VTODO
        UID:child@x
        SUMMARY:Socks
        RELATED-TO:parent@x
        END:VTODO
        END:VCALENDAR
    """.trimIndent()

    private fun calendar(allowsTasks: Boolean = true) = CalendarEntity(
        id = "cal", accountId = "acc", name = "Home", color = null, timeZone = null, defaultCategoryId = null,
        defaultReminders = emptyList(), readOnly = false, sortOrder = 0, version = "1", allowsTasks = allowsTasks,
    )

    @Before
    fun setUp() {
        db = Room.inMemoryDatabaseBuilder(ApplicationProvider.getApplicationContext(), AppDatabase::class.java).allowMainThreadQueries().build()
        changes = LocalChanges(db, Clock.systemUTC()) {}
    }

    @After
    fun tearDown() = db.close()

    @Test
    fun `reads series, all-day events and tasks, skipping cancelled ones`() {
        val p = IcsImport.parse(file, berlin)
        assertNull(p.problem)
        assertEquals(listOf("Standup", "Holiday"), p.events.map { it.event.title })
        val standup = p.events[0]
        assertEquals("Europe/Berlin", standup.event.timeZone)
        assertEquals(1, standup.overrides.size)
        assertEquals(2, standup.event.exDates.size) // the deleted one and the edited one
        assertEquals(listOf(10), standup.event.reminders.map { it.minutesBefore })
        val holiday = p.events[1].event
        assertTrue(holiday.allDay)
        assertEquals(java.time.LocalDate.of(2026, 12, 26).toEpochDay() * 86_400_000L, holiday.end)
        assertEquals(listOf("Pack", "Socks"), p.tasks.map { it.task.title })
    }

    @Test
    fun `cancellations and garbage are refused`() {
        assertNotNull(IcsImport.parse(file.replace("METHOD:REQUEST", "METHOD:CANCEL")).problem)
        assertNotNull(IcsImport.parse("hello").problem)
        assertNotNull(IcsImport.parse("BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n").problem)
    }

    @Test
    fun `imports as plain copies with exclusions, edited occurrences and subtasks`() = runBlocking {
        val n = IcsImport.import(IcsImport.parse(file, berlin), calendar(), AccountKind.CALENDARIT, changes, berlin)
        assertEquals(4, n)
        val ops = db.outbox().forAccount("acc")
        assertEquals(
            listOf(Ops.EVENT_CREATE, Ops.OCCURRENCE_DELETE, Ops.OCCURRENCE_UPSERT, Ops.EVENT_CREATE, Ops.TASK_CREATE, Ops.TASK_CREATE),
            ops.map { it.op },
        )
        // Nobody gets invited from an imported invitation.
        assertTrue(ops.first().data!!.contains("\"attendees\":[]"))
        val events = db.events().observeLive().first().map { it.data }
        val standup = events.first { it.title == "Standup" }
        assertTrue(standup.attendees.isEmpty())
        assertNull(standup.organizerEmail)
        assertEquals("cal", standup.calendarId)
        assertEquals(2, standup.exDates.size)
        val tasks = db.tasks().observeLive().first().map { it.data }
        val parent = tasks.first { it.title == "Pack" }
        assertEquals(parent.id, tasks.first { it.title == "Socks" }.parentId)
    }

    @Test
    fun `a calendar without tasks takes only the appointments`() = runBlocking {
        val n = IcsImport.import(IcsImport.parse(file, berlin), calendar(allowsTasks = false), AccountKind.CALDAV, changes, berlin)
        assertEquals(2, n)
        assertTrue(db.tasks().observeLive().first().isEmpty())
    }

    private fun custom(tzid: String, zone: String, start: String = "20270112T180000", more: String = "") = """
        BEGIN:VCALENDAR
        VERSION:2.0
        BEGIN:VTIMEZONE
        TZID:$tzid
        ${zone.trimIndent().lines().joinToString("\n        ")}
        END:VTIMEZONE
        BEGIN:VEVENT
        UID:custom@x
        SUMMARY:Dinner
        DTSTART;TZID="${tzid.replace("\\", "")}":$start
        DURATION:PT1H
        ${more.ifEmpty { "X-NONE:1" }}
        END:VEVENT
        END:VCALENDAR
    """.trimIndent()

    private val centralEurope = """
        BEGIN:STANDARD
        DTSTART:16010101T030000
        TZOFFSETFROM:+0200
        TZOFFSETTO:+0100
        RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=-1SU;BYMONTH=10
        END:STANDARD
        BEGIN:DAYLIGHT
        DTSTART:16010101T020000
        TZOFFSETFROM:+0100
        TZOFFSETTO:+0200
        RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=-1SU;BYMONTH=3
        END:DAYLIGHT
    """

    private fun fixed(offset: String) = "BEGIN:STANDARD\nDTSTART:19700101T000000\nTZOFFSETFROM:$offset\nTZOFFSETTO:$offset\nEND:STANDARD"

    private val chicago = ZoneId.of("America/Chicago")
    private fun at(text: String) = java.time.Instant.parse(text).toEpochMilli()

    @Test
    fun `a zone the file defines itself is read by its definition`() {
        val e = IcsImport.parse(custom("Custom Berlin", centralEurope), chicago).events.single().event
        assertEquals(at("2027-01-12T17:00:00Z"), e.start)
        assertEquals(at("2027-01-12T18:00:00Z"), e.end)
        assertEquals("Europe/Berlin", e.timeZone)
        // In summer, on its summer clock.
        assertEquals(at("2027-07-12T16:00:00Z"), IcsImport.parse(custom("Custom Berlin", centralEurope, "20270712T180000"), chicago).events.single().event.start)
    }

    @Test
    fun `Outlook's zone names, escaped in the definition, are understood`() {
        val e = IcsImport.parse(custom("(UTC+01:00) Amsterdam\\, Berlin\\, Bern", centralEurope), chicago).events.single().event
        assertEquals(at("2027-01-12T17:00:00Z"), e.start)
        assertEquals("Europe/Amsterdam", e.timeZone)
    }

    @Test
    fun `a definition without summer time keeps its offset`() {
        val e = IcsImport.parse(custom("Custom Berlin", fixed("+0100")), chicago).events.single().event
        assertEquals(at("2027-01-12T17:00:00Z"), e.start)
    }

    @Test
    fun `clocks no real zone keeps still give the right moment`() {
        val e = IcsImport.parse(custom("Ship", fixed("+0117")), chicago).events.single().event
        assertEquals(at("2027-01-12T16:43:00Z"), e.start)
        assertNull(e.timeZone)
    }

    @Test
    fun `a series in such a zone keeps its exclusions`() {
        val more = "RRULE:FREQ=WEEKLY;COUNT=3\n        EXDATE;TZID=Custom Berlin:20270119T180000"
        val e = IcsImport.parse(custom("Custom Berlin", centralEurope, more = more), chicago).events.single().event
        assertEquals(listOf(at("2027-01-19T17:00:00Z")), e.exDates)
    }

    @Test
    fun `a broken definition is ignored`() {
        val e = IcsImport.parse(custom("Custom Berlin", "BEGIN:STANDARD\nDTSTART:nonsense\nTZOFFSETTO:+9900\nEND:STANDARD"), chicago).events.single().event
        assertEquals("America/Chicago", e.timeZone)
    }

    @Test
    fun `files are read in the encodings programs write them in`() {
        val text = custom("Custom Berlin", centralEurope).replace("Dinner", "Übung für Zoë")
        for (bytes in listOf(
            text.toByteArray(), "\uFEFF$text".toByteArray(), "\uFEFF$text".toByteArray(Charsets.UTF_16LE), "\uFEFF$text".toByteArray(Charsets.UTF_16BE),
            text.toByteArray(charset("windows-1252")),
        )) assertEquals("Übung für Zoë", IcsImport.parse(IcsImport.decode(bytes), berlin).events.single().event.title)
    }

    @Test(timeout = 20_000)
    fun `a large attachment in the file doesn't hold it up`() {
        val attachment = "ATTACH;ENCODING=BASE64;VALUE=BINARY:" + "QUJD".repeat(1_000_000).chunked(74).joinToString("\r\n ")
        val text = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:big@x\r\nSUMMARY:Dinner\r\nDTSTART:20270112T170000Z\r\n$attachment\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n"
        assertEquals("Dinner", IcsImport.parse(text, berlin).events.single().event.title)
    }

    @Test
    fun `a file with too many entries says so`() {
        fun many(n: Int) = "BEGIN:VCALENDAR\r\n" + (1..n).joinToString("") { "BEGIN:VEVENT\r\nUID:$it@x\r\nDTSTART:20270112T170000Z\r\nEND:VEVENT\r\n" } + "END:VCALENDAR\r\n"
        assertEquals(IcsImport.MAX_ITEMS to false, IcsImport.parse(many(IcsImport.MAX_ITEMS), berlin).let { it.events.size to it.more })
        assertEquals(IcsImport.MAX_ITEMS to true, IcsImport.parse(many(IcsImport.MAX_ITEMS + 1), berlin).let { it.events.size to it.more })
    }
}
