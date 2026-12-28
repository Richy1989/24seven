package org.hyperstarit.twentyfourseven.importing

import java.time.ZoneId
import java.util.UUID
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.caldav.DavContext
import org.hyperstarit.twentyfourseven.caldav.DavMapping
import org.hyperstarit.twentyfourseven.caldav.DavSeries
import org.hyperstarit.twentyfourseven.caldav.DavTask
import org.hyperstarit.twentyfourseven.caldav.ICal
import org.hyperstarit.twentyfourseven.data.db.AccountKind
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.str
import org.hyperstarit.twentyfourseven.sync.LocalChanges

/**
 * An .ics file (opened or shared from another app) as the appointments and tasks it holds.
 *
 * Outside input: the file is read with the CalDAV parser (which never throws), bounded in size
 * and items, and taken in as plain copies: guests and organizer are dropped, so importing an
 * invitation never sends invitations from the user's account, and nothing claims to answer one.
 */
object IcsImport {
    const val MAX_BYTES = 5 * 1024 * 1024
    const val MAX_ITEMS = 1000

    data class Parsed(
        val events: List<DavSeries>, val tasks: List<DavTask>, val problem: String? = null,
        /** The file holds more than [MAX_ITEMS]: only the first ones are here. */
        val more: Boolean = false,
    ) {
        val isEmpty get() = events.isEmpty() && tasks.isEmpty()
    }

    /**
     * A file's bytes as text: UTF-8 or UTF-16 by its byte order mark, else UTF-8 — and when it
     * isn't valid UTF-8, Windows-1252, which older Windows programs write.
     */
    fun decode(bytes: ByteArray): String {
        fun starts(vararg b: Int) = bytes.size >= b.size && b.indices.all { bytes[it] == b[it].toByte() }
        return when {
            starts(0xFF, 0xFE) || starts(0xFE, 0xFF) -> String(bytes, Charsets.UTF_16)
            else -> runCatching { Charsets.UTF_8.newDecoder().decode(java.nio.ByteBuffer.wrap(bytes)).toString() }
                .getOrElse { String(bytes, java.nio.charset.Charset.forName("windows-1252")) }
        }
    }

    fun parse(text: String, floating: ZoneId = ZoneId.systemDefault()): Parsed {
        val root = ICal.parse(text) ?: return Parsed(emptyList(), emptyList(), str(R.string.not_calendar_file))
        when (root.prop("METHOD")?.value?.trim()?.uppercase()) {
            "CANCEL" -> return Parsed(emptyList(), emptyList(), str(R.string.import_cancellation))
            "REPLY" -> return Parsed(emptyList(), emptyList(), str(R.string.import_reply))
        }
        val ctx = DavContext(accountId = "", calendarId = "", floating = floating, me = emptySet())
        // One series per UID: the master and its edited occurrences (a file may hold many series).
        val groups = LinkedHashMap<String, MutableList<org.hyperstarit.twentyfourseven.caldav.ICalComponent>>()
        for (e in root.children("VEVENT")) {
            if (e.prop("STATUS")?.value?.trim().equals("CANCELLED", true) && e.prop("RECURRENCE-ID") == null) continue
            val uid = e.prop("UID")?.value?.trim()?.takeIf { it.isNotEmpty() } ?: UUID.randomUUID().toString()
            groups.getOrPut(uid) { mutableListOf() } += e
        }
        val events = groups.values.asSequence()
            .mapNotNull { DavMapping.readSeries(it, UUID.randomUUID().toString(), null, ctx) }
            .take(MAX_ITEMS + 1).toList()
        val tasks = root.children("VTODO").asSequence()
            .map { DavMapping.readTask(it, UUID.randomUUID().toString(), null, ctx) }
            .take((MAX_ITEMS + 1 - events.size).coerceAtLeast(0)).toList()
        val parsed = Parsed(events.take(MAX_ITEMS), tasks.take(MAX_ITEMS - events.size.coerceAtMost(MAX_ITEMS)), more = events.size + tasks.size > MAX_ITEMS)
        return if (parsed.isEmpty) parsed.copy(problem = str(R.string.import_empty)) else parsed
    }

    /** Adds what [parsed] holds (what [calendar] can take) to it, all or nothing; returns how many were added. */
    suspend fun import(parsed: Parsed, calendar: CalendarEntity, accountKind: String, changes: LocalChanges, floating: ZoneId = ZoneId.systemDefault()): Int {
        var added = 0
        changes.together { added = add(parsed, calendar, accountKind, changes, floating) }
        return added
    }

    private suspend fun add(parsed: Parsed, calendar: CalendarEntity, accountKind: String, changes: LocalChanges, floating: ZoneId): Int {
        // CalDAV categories are names; a 24seven server's are ids of its own, which a file can't name.
        val keepCategories = accountKind == AccountKind.CALDAV
        var added = 0
        if (calendar.allowsEvents) for (s in parsed.events) {
            val e = s.event
            val zone = if (e.allDay) e.timeZone else e.timeZone ?: calendar.timeZone ?: floating.id
            val master = e.copy(
                id = UUID.randomUUID().toString(), accountId = calendar.accountId, calendarId = calendar.id,
                categoryId = if (keepCategories) e.categoryId else null, color = if (keepCategories) e.color else null,
                timeZone = zone, exDates = emptyList(), rDates = if (keepCategories) e.rDates else emptyList(), attendees = emptyList(), invitationStatus = null, organizerEmail = null, version = null,
            )
            val id = changes.createEvent(master)
            if (master.recurrence != null) {
                // Exclusions and edited occurrences go as their own changes: a create carries neither.
                val edited = s.overrides.map { it.recurrenceId }.toSet()
                for (rid in e.exDates.filter { it !in edited }) changes.deleteOccurrence(calendar.accountId, id, rid)
                // A 24seven server takes no extra dates (RDATE) with a new series: they come as appointments of their own.
                if (!keepCategories) for (at in e.rDates.filter { it !in e.exDates }) {
                    changes.createEvent(master.copy(id = UUID.randomUUID().toString(), start = at, end = e.end?.let { at + (it - e.start) }, recurrence = null))
                }
                for (o in s.overrides) {
                    changes.editOccurrence(
                        calendar.accountId, id, o.recurrenceId,
                        master.copy(
                            id = id, title = o.title, description = o.description, location = o.location,
                            categoryId = if (keepCategories) o.categoryId else null, start = o.start, end = o.end,
                            allDay = o.allDay, timeZone = o.timeZone ?: zone, reminders = o.reminders, recurrence = null,
                        ),
                    )
                }
            }
            added++
        }
        if (calendar.allowsTasks) {
            // Subtasks are one level deep: a deeper one goes onto its top task, as on the server.
            val byUid = parsed.tasks.associateBy { it.uid }
            fun top(t: DavTask): DavTask? {
                var parent = t.relatedUid?.let(byUid::get) ?: return null
                repeat(8) { parent = parent.relatedUid?.let(byUid::get)?.takeIf { it !== t } ?: return parent }
                return null
            }
            val ids = HashMap<String, String>()
            val (children, tops) = parsed.tasks.partition { top(it) != null }
            for (t in tops + children) {
                val parentId = top(t)?.let { ids[it.uid] }
                val id = changes.createTask(
                    t.task.copy(
                        id = UUID.randomUUID().toString(), accountId = calendar.accountId, calendarId = calendar.id,
                        parentId = parentId, version = null,
                    ),
                )
                ids.putIfAbsent(t.uid, id)
                added++
            }
        }
        return added
    }
}
