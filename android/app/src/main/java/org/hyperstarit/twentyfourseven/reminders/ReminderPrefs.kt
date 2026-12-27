package org.hyperstarit.twentyfourseven.reminders

import android.content.Context
import androidx.core.content.edit
import java.time.LocalDate
import java.time.LocalTime

/**
 * Device-only reminder state, in plain SharedPreferences (read synchronously when an alarm fires):
 * whether reminders ring here, which alarms are set, and which reminders already rang (so a
 * reschedule never rings one twice). Nothing in it is secret: keys are ids and times.
 */
class ReminderPrefs(context: Context) {
    private val prefs = context.getSharedPreferences("reminders", Context.MODE_PRIVATE)

    var enabled: Boolean
        get() = prefs.getBoolean(ENABLED, true)
        set(value) = prefs.edit { putBoolean(ENABLED, value) }

    /** Whether the app already asked for the notification permission once. */
    var askedForPermission: Boolean
        get() = prefs.getBoolean(ASKED, false)
        set(value) = prefs.edit { putBoolean(ASKED, value) }

    var scheduled: Set<String>
        get() = prefs.getStringSet(SCHEDULED, emptySet()).orEmpty()
        set(value) = prefs.edit { putStringSet(SCHEDULED, value) }

    @Synchronized
    fun fired(): Set<String> = prefs.getStringSet(FIRED, emptySet()).orEmpty().map { it.substringBeforeLast('|') }.toSet()

    /** Notes [key] as rung; forgets what rang more than three days ago. */
    @Synchronized
    fun markFired(key: String, now: Long) {
        val keep = prefs.getStringSet(FIRED, emptySet()).orEmpty()
            .filter { (it.substringAfterLast('|').toLongOrNull() ?: 0) > now - KEEP_FIRED }
        prefs.edit { putStringSet(FIRED, (keep + "$key|$now").toSet()) }
    }

    /** "Today's briefing" on the lock screen, once a day at [briefingTime]. Off until turned on. */
    var briefingOn: Boolean
        get() = prefs.getBoolean(BRIEFING_ON, false)
        set(value) = prefs.edit { putBoolean(BRIEFING_ON, value) }

    var briefingTime: LocalTime
        get() = LocalTime.ofSecondOfDay(prefs.getInt(BRIEFING_MINUTES, 6 * 60 + 30) * 60L)
        set(value) = prefs.edit { putInt(BRIEFING_MINUTES, value.hour * 60 + value.minute) }

    /** The last day a briefing fired for (shown or, with nothing on, skipped): once a day. */
    var briefingShown: LocalDate?
        get() = prefs.getString(BRIEFING_SHOWN, null)?.let { runCatching { LocalDate.parse(it) }.getOrNull() }
        set(value) = prefs.edit { putString(BRIEFING_SHOWN, value?.toString()) }

    /** Kept tasks this phone has an alarm or a notification up for (to take down when they drop out). */
    var kept: Set<String>
        get() = prefs.getStringSet(KEPT, emptySet()).orEmpty()
        set(value) = prefs.edit { putStringSet(KEPT, value) }

    /** Kept tasks swiped away or snoozed: key → when they come back, epoch ms. */
    @Synchronized
    fun keptLater(): Map<String, Long> = prefs.getStringSet(KEPT_LATER, emptySet()).orEmpty().associate {
        it.substringBeforeLast('|') to (it.substringAfterLast('|').toLongOrNull() ?: 0)
    }

    @Synchronized
    fun setKeptLater(key: String, until: Long) {
        val rest = keptLater() - key
        prefs.edit { putStringSet(KEPT_LATER, (rest + (key to until)).map { "${it.key}|${it.value}" }.toSet()) }
    }

    /** Keeps only [keys]' entries, and only those not yet over. */
    @Synchronized
    fun pruneKeptLater(keys: Set<String>, now: Long) {
        val keep = keptLater().filter { it.key in keys && it.value > now }
        prefs.edit { putStringSet(KEPT_LATER, keep.map { "${it.key}|${it.value}" }.toSet()) }
    }

    /** Snoozed reminders and when they ring again: a restart takes their alarms away. */
    @Synchronized
    fun snoozed(): List<Pair<PlannedReminder, Long>> = prefs.getStringSet(SNOOZED, emptySet()).orEmpty().mapNotNull { text ->
        runCatching {
            val o = org.json.JSONObject(text)
            PlannedReminder(
                o.getString("key"), o.getLong("at"), PlannedReminder.Kind.valueOf(o.getString("kind")), o.getString("account"), o.getString("item"),
                o.getString("title"), o.getLong("begins"), o.getBoolean("allDay"), if (o.isNull("location")) null else o.getString("location"),
            ) to o.getLong("at")
        }.getOrNull()
    }

    @Synchronized
    fun addSnoozed(r: PlannedReminder, at: Long) {
        val text = org.json.JSONObject().put("key", r.key).put("at", at).put("kind", r.kind.name).put("account", r.accountId).put("item", r.itemId)
            .put("title", r.title).put("begins", r.begins).put("allDay", r.allDay).put("location", r.location ?: org.json.JSONObject.NULL).toString()
        val others = prefs.getStringSet(SNOOZED, emptySet()).orEmpty().filter { keyOf(it) != r.key }
        prefs.edit { putStringSet(SNOOZED, (others + text).toSet()) }
    }

    @Synchronized
    fun forgetSnoozed(key: String) {
        val now = prefs.getStringSet(SNOOZED, emptySet()).orEmpty()
        val rest = now.filter { keyOf(it) != key }.toSet()
        if (rest.size != now.size) prefs.edit { putStringSet(SNOOZED, rest) }
    }

    private fun keyOf(text: String) = runCatching { org.json.JSONObject(text).getString("key") }.getOrNull()

    private companion object {
        const val SNOOZED = "snoozed"
        const val BRIEFING_ON = "briefing_on"
        const val BRIEFING_MINUTES = "briefing_minutes"
        const val BRIEFING_SHOWN = "briefing_shown"
        const val KEPT = "kept"
        const val KEPT_LATER = "kept_later"
        const val ENABLED = "enabled"
        const val ASKED = "asked_permission"
        const val SCHEDULED = "scheduled"
        const val FIRED = "fired"
        const val KEEP_FIRED = 3 * 86_400_000L
    }
}
