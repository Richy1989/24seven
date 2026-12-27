package org.hyperstarit.twentyfourseven.importing

import java.io.File
import java.time.Instant
import java.time.ZoneId
import java.time.ZoneOffset
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * A calendar file means the same on the phone as on the web: testdata/ics-vectors.json holds files
 * as other programs write them, with what the server's import makes of each
 * (CalendarIT.Tests/IcsVectorsTests). Where the app differs on purpose, the entry says so in "app".
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35], application = android.app.Application::class)
class IcsVectorsTest {
    private fun iso(ms: Long?) = ms?.let { JsonPrimitive(Instant.ofEpochMilli(it).toString()) } ?: JsonNull
    private fun text(s: String?) = JsonPrimitive(s)
    private fun dates(l: List<Long>) = JsonArray(l.distinct().sorted().map(::iso))
    private fun numbers(l: List<Int>) = JsonArray(l.distinct().sorted().map { JsonPrimitive(it) })

    private fun read(ics: String): JsonArray {
        val p = IcsImport.parse(ics, ZoneOffset.UTC)
        val events = p.events.sortedWith(compareBy({ it.event.title }, { it.event.start })).map { s ->
            val e = s.event
            JsonObject(
                mapOf(
                    "title" to text(e.title), "description" to text(e.description), "location" to text(e.location),
                    "start" to iso(e.start), "end" to iso(e.end), "allDay" to JsonPrimitive(e.allDay), "timeZone" to text(e.timeZone), "rule" to text(e.recurrence),
                    "exDates" to dates(e.exDates), "rDates" to dates(e.rDates), "reminders" to numbers(e.reminders.map { it.minutesBefore }),
                    "edited" to JsonArray(
                        s.overrides.sortedBy { it.recurrenceId }.map { o ->
                            JsonObject(mapOf("occurrence" to iso(o.recurrenceId), "title" to text(o.title), "start" to iso(o.start), "end" to iso(o.end), "allDay" to JsonPrimitive(o.allDay)))
                        },
                    ),
                ),
            )
        }
        val tasks = p.tasks.map { it.task }.sortedBy { it.title }.map { t ->
            JsonObject(
                mapOf(
                    "task" to text(t.title), "notes" to text(t.notes), "due" to iso(t.due), "dueAllDay" to JsonPrimitive(t.dueAllDay), "status" to text(t.status),
                    "priority" to JsonPrimitive(when (t.priority) { "high" -> 1; "normal" -> 5; "low" -> 9; else -> 0 }), "reminders" to numbers(t.reminders.map { it.minutesBefore }),
                ),
            )
        }
        return JsonArray(events + tasks)
    }

    /** What may be written differently and mean the same: no zone and UTC, a one-day end, a zone with the same clocks. */
    private fun normal(e: JsonElement, sameClocks: Boolean): JsonElement = when (e) {
        is JsonArray -> JsonArray(e.map { normal(it, sameClocks) })
        is JsonObject -> JsonObject(
            e.mapValues { (k, v) ->
                when {
                    k == "timeZone" && sameClocks && v is JsonPrimitive && v.contentOrNull != null ->
                        ZoneId.of(v.content).rules.let { r -> JsonPrimitive("${r.getOffset(Instant.parse("2027-01-12T17:00:00Z"))} ${r.getOffset(Instant.parse("2027-07-12T17:00:00Z"))}") }
                    k == "timeZone" && v is JsonPrimitive && v.contentOrNull in setOf("UTC", "Etc/UTC", "GMT", "Etc/GMT") -> JsonNull
                    else -> normal(v, sameClocks)
                }
            }.filterValues { it != JsonNull && it != JsonPrimitive("") }
                // An all-day event without an end is that one day; a missing title is shown as such.
                .let { m -> if (m["allDay"] == JsonPrimitive(true) && m["end"] == m["start"]) m - "end" else m }
                .let { m -> if (m["title"] == JsonPrimitive("(untitled)")) m - "title" else m },
        )
        else -> e
    }

    @Test
    fun everyFile_IsReadAsOnTheServer() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, "testdata/ics-vectors.json") }.first { it.isFile }
        val failures = mutableListOf<String>()
        for (v in Json.parseToJsonElement(file.readText()).jsonArray.map { it.jsonObject }) {
            val same = v["sameClocks"] != null
            val got = normal(read(v["ics"]!!.jsonArray.joinToString("\r\n", postfix = "\r\n") { it.jsonPrimitive.content }), same)
            // A file the server refuses holds nothing for the app either.
            val expected = normal((v["app"] ?: v["expected"]!!) as? JsonArray ?: JsonArray(emptyList()), same)
            if (got != expected) failures += "${v["name"]!!.jsonPrimitive.content}:\n  server $expected\n  app    $got"
        }
        assertEquals(failures.joinToString("\n"), 0, failures.size)
    }
}
