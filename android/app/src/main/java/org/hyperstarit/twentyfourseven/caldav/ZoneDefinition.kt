package org.hyperstarit.twentyfourseven.caldav

import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.concurrent.ConcurrentHashMap
import org.hyperstarit.twentyfourseven.calendar.Recurrence

/** A zone defined in the resource itself: the real one with the same clocks ([id]), or null when there is none. */
internal class OwnZone(val id: String?, val definition: ZoneDefinition)

/**
 * A VTIMEZONE under a name no tz database knows (Outlook's "(UTC+01:00) Amsterdam, Berlin, …",
 * "Customized Time Zone"): its offsets around the event, and the real zone that keeps the same
 * clocks. The app's counterpart of the server's ZoneDefinition, by the same rules.
 *
 * Outside input: components, transitions and lookups are bounded, and nothing here throws.
 */
internal class ZoneDefinition private constructor(
    /** UTC second → offset from then on, in order. */
    private val transitions: List<Pair<Long, Int>>,
    private val initial: Int,
    private val year: Int,
) {
    private fun offsetAt(utc: Long): Int = transitions.lastOrNull { it.first <= utc }?.second ?: initial

    /** A wall-clock time in this zone (as if it were UTC, in seconds) as UTC. */
    fun toUtc(wall: Long): Long = wall - offsetAt(wall - offsetAt(wall))

    /**
     * The real zone that keeps exactly these clocks this year and the next. Of several, the one
     * whose city [tzid] names first, then this phone's own, then one that stands for a Windows
     * zone (Europe/Berlin rather than Africa/Ceuta).
     */
    fun match(tzid: String): String? {
        val here = ZoneId.systemDefault().id
        val key = "$here\n$tzid\n$year\n$initial\n$transitions"
        matches[key]?.let { return it.ifEmpty { null } }
        val found = findMatch(tzid, here)
        if (matches.size < MAX_CACHED) matches[key] = found.orEmpty()
        return found
    }

    private fun findMatch(tzid: String, here: String): String? {
        fun second(y: Int, month: Int, day: Int) = LocalDate.of(y, month, day).atTime(12, 0).toEpochSecond(ZoneOffset.UTC)
        val from = second(year, 1, 1)
        val to = second(year + 2, 1, 1)
        // Every twelve hours, and either side of each change: a zone that changes at another moment differs there.
        val samples = (from until to step 43_200L).toList() +
            transitions.map { it.first }.filter { it in from..to }.flatMap { listOf(it - 60, it + 60) }
        val expected = samples.map(::offsetAt)
        val probes = listOf(second(year, 1, 15), second(year, 7, 15)) // the cheap test first: most zones fail it
        return ZoneId.getAvailableZoneIds().asSequence()
            .filter { it.substringBefore('/') in REGIONS }
            .filter { id ->
                val rules = ZoneId.of(id).rules
                fun offset(at: Long) = rules.getOffset(Instant.ofEpochSecond(at)).totalSeconds
                probes.all { offset(it) == offsetAt(it) } && samples.indices.all { offset(samples[it]) == expected[it] }
            }
            .minWithOrNull(
                compareBy(
                    { id -> tzid.indexOf(id.substringAfterLast('/').replace('_', ' '), ignoreCase = true).let { if (it < 0) Int.MAX_VALUE else it } },
                    { id -> if (id == here) 0 else if (standsForWindowsZone(id)) 1 else 2 },
                    { id -> id },
                ),
            )
    }

    companion object {
        private const val MAX_COMPONENTS = 20
        private const val MAX_ONSETS = 50
        private const val MAX_CACHED = 512
        private const val MAX_ZONES = 64
        private const val MAX_OFFSET = 18 * 3600
        private val REGIONS = setOf("Africa", "America", "Antarctica", "Asia", "Atlantic", "Australia", "Europe", "Indian", "Pacific")
        private val LOCAL = DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss")
        private val matches = ConcurrentHashMap<String, String>()

        private fun standsForWindowsZone(id: String): Boolean = runCatching {
            android.icu.util.TimeZone.getWindowsID(id)?.let { android.icu.util.TimeZone.getIDForWindowsID(it, "001") } == id
        }.getOrDefault(false)

        /** Gives every property of [root] whose TZID is no zone name, but is defined there, its [ICalProperty.ownZone]. */
        fun resolve(root: ICalComponent) {
            val defined = HashMap<String, ICalComponent>()
            for (z in root.children("VTIMEZONE")) {
                val name = z.prop("TZID") ?: continue
                // The name is escaped here, but not where a property's parameter uses it.
                for (id in listOf(name.value.trim(), name.text.trim())) if (ICalTime.zoneOf(id) == null) defined.putIfAbsent(id, z)
            }
            if (defined.isEmpty()) return
            val read = HashMap<Pair<String, Int>, OwnZone?>()
            fun walk(c: ICalComponent) {
                if (c.name == "VTIMEZONE") return
                for (p in c.properties) {
                    val tzid = p.param("TZID")?.trim() ?: continue
                    val zone = defined[tzid] ?: continue
                    val year = p.value.trim().take(4).toIntOrNull() ?: continue
                    val key = tzid to year
                    if (key !in read) {
                        if (read.size >= MAX_ZONES) continue
                        read[key] = read(zone, year)?.let { OwnZone(it.match(tzid), it) }
                    }
                    p.ownZone = read[key]
                }
                c.components.forEach(::walk)
            }
            walk(root)
        }

        /** [zone]'s offsets from the year before [year] to the year after; null when it defines none. */
        fun read(zone: ICalComponent, year: Int): ZoneDefinition? = runCatching {
            if (year !in 1600..2199) return null
            val windowStart = LocalDate.of(year - 1, 1, 1).atStartOfDay()
            val windowEnd = LocalDate.of(year + 2, 1, 1).atStartOfDay()
            val changes = ArrayList<Triple<Long, Int, Int>>() // when, offset after, offset before
            for (c in (zone.children("STANDARD") + zone.children("DAYLIGHT")).take(MAX_COMPONENTS)) {
                val to = offset(c.prop("TZOFFSETTO")?.value) ?: continue
                val before = offset(c.prop("TZOFFSETFROM")?.value) ?: to
                for (onset in runCatching { onsets(c, windowStart, windowEnd) }.getOrDefault(emptyList())) {
                    changes += Triple(onset.toEpochSecond(ZoneOffset.UTC) - before, to, before)
                }
            }
            if (changes.isEmpty()) return null
            changes.sortBy { it.first }
            ZoneDefinition(changes.map { it.first to it.second }, changes.first().third, year)
        }.getOrNull()

        /** When [c] takes effect, on the wall clock: its DTSTART, its yearly rule's dates near the window, its RDATEs. */
        private fun onsets(c: ICalComponent, windowStart: LocalDateTime, windowEnd: LocalDateTime): List<LocalDateTime> {
            val start = local(c.prop("DTSTART")?.value) ?: return emptyList()
            val out = ArrayList<LocalDateTime>()
            if (start < windowEnd) out += start
            val rule = c.prop("RRULE")?.value?.trim()?.uppercase()
            if (rule != null && "FREQ=YEARLY" in rule) {
                // A yearly rule's dates don't depend on DTSTART's year: no walk up from 1601. COUNT does count from it.
                val near = windowStart.year - 2
                val seed = if ("COUNT=" !in rule && start.year < near) start.withYear(near) else start
                fun millis(t: LocalDateTime) = t.toInstant(ZoneOffset.UTC).toEpochMilli()
                Recurrence.expand(millis(seed), millis(seed), "UTC", rule, emptyList(), millis(windowStart.minusYears(1)), millis(windowEnd), allDay = false)
                    .take(MAX_ONSETS).mapTo(out) { LocalDateTime.ofInstant(Instant.ofEpochMilli(it.start), ZoneOffset.UTC) }
            }
            c.props("RDATE").flatMap { ICal.splitList(it.value) }.take(MAX_ONSETS).mapNotNull(::local).filterTo(out) { it < windowEnd }
            return out
        }

        private fun local(text: String?): LocalDateTime? = text?.let { runCatching { LocalDateTime.parse(it.trim().take(15), LOCAL) }.getOrNull() }

        /** "+0100", "-0330", "+001640" in seconds. */
        private fun offset(text: String?): Int? {
            val m = OFFSET.matchEntire(text?.trim().orEmpty()) ?: return null
            val (sign, h, min, s) = m.destructured
            val total = h.toInt() * 3600 + min.toInt() * 60 + (s.toIntOrNull() ?: 0)
            return (if (sign == "-") -total else total).takeIf { total <= MAX_OFFSET }
        }

        private val OFFSET = Regex("([+-]?)([0-9]{2})([0-9]{2})([0-9]{2})?")
    }
}
