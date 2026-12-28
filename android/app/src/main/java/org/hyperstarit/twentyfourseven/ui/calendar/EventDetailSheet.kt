package org.hyperstarit.twentyfourseven.ui.calendar

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.unit.dp
import java.time.format.TextStyle
import java.util.Locale
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.calendar.Occurrence
import org.hyperstarit.twentyfourseven.calendar.Recurrence
import org.hyperstarit.twentyfourseven.calendar.RepeatRule
import org.hyperstarit.twentyfourseven.plural
import org.hyperstarit.twentyfourseven.str
import org.hyperstarit.twentyfourseven.ui.theme.Banner
import org.hyperstarit.twentyfourseven.ui.theme.Brand
import org.hyperstarit.twentyfourseven.ui.theme.GhostButton
import org.hyperstarit.twentyfourseven.ui.theme.Glyphs
import org.hyperstarit.twentyfourseven.ui.theme.PrimaryButton
import org.hyperstarit.twentyfourseven.ui.theme.SectionLabel
import org.hyperstarit.twentyfourseven.ui.theme.Segmented

/** An appointment's details, with edit and delete — or, for an invitation, the answer to it. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun EventDetailSheet(
    o: Occurrence,
    formats: Formats,
    onDismiss: () -> Unit,
    onEdit: () -> Unit,
    onDelete: () -> Unit,
    onRespond: (String) -> Unit,
) {
    val c = Brand.colors
    val color = parseColor(o.color) ?: c.accent
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        containerColor = c.surface,
        scrimColor = c.overlay.copy(alpha = 0.55f),
        dragHandle = { Box(Modifier.padding(top = 10.dp, bottom = 6.dp).size(40.dp, 4.dp).clip(RoundedCornerShape(2.dp)).background(c.hairlineStrong)) },
    ) {
        Column(
            Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 28.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Row(verticalAlignment = Alignment.Top, modifier = Modifier.padding(bottom = 10.dp)) {
                Box(Modifier.padding(top = 7.dp).size(14.dp).clip(RoundedCornerShape(4.dp)).background(color))
                Column(Modifier.padding(start = 14.dp)) {
                    Text(o.title, style = MaterialTheme.typography.headlineSmall, color = c.text)
                    val date = if (o.allDay) Recurrence.dateOf(o.start) else java.time.Instant.ofEpochMilli(o.start).atZone(formats.zone).toLocalDate()
                    Text(formats.longDate(date), style = MaterialTheme.typography.bodyMedium, color = c.textDim, modifier = Modifier.padding(top = 2.dp))
                }
            }
            Detail(Glyphs.clock, formats.span(o))
            o.recurrence?.let { Detail(Glyphs.repeat, describeRule(it)) }
            o.location?.takeIf { it.isNotBlank() }?.let { Detail(Glyphs.pin, it) }
            Detail(Glyphs.calendar, if (o.readOnly) str(R.string.read_only_suffix, o.calendarName) else o.calendarName, dot = color)
            if (!o.allDay && o.timeZone != null && o.timeZone != formats.zone.id) Detail(Glyphs.globe, o.timeZone)
            if (o.reminders.isNotEmpty()) {
                Detail(Glyphs.bell, o.reminders.joinToString("\n") { reminderText(it.minutesBefore, o.allDay).let { text -> if (it.channel == "Email") str(R.string.via_email, text) else text } })
            }
            o.organizerEmail?.let { Detail(Glyphs.mail, str(R.string.invited_by, it)) }
            if (o.attendees.isNotEmpty()) Detail(Glyphs.users, o.attendees.joinToString("\n") { "${it.name ?: it.email} · ${statusWord(it.status)}" })
            o.description?.takeIf { it.isNotBlank() }?.let { Detail(Glyphs.text, it) }
            if (!o.readOnly && o.invitationStatus != null) {
                SectionLabel(str(R.string.going_question), Modifier.padding(top = 14.dp, bottom = 6.dp))
                Segmented(
                    listOf("Accepted" to str(R.string.rsvp_yes), "Tentative" to str(R.string.rsvp_maybe), "Declined" to str(R.string.rsvp_no)),
                    o.invitationStatus, { s: String? -> s?.let(onRespond) }, Modifier.fillMaxWidth(),
                )
            }
            Spacer(Modifier.height(16.dp))
            if (!o.readOnly) {
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    // A received invitation is the organizer's to change: only answering and removing it.
                    if (o.invitationStatus == null) PrimaryButton(str(R.string.edit), onEdit, Modifier.weight(1f), icon = Glyphs.edit)
                    GhostButton(str(R.string.delete), onDelete, Modifier.weight(if (o.invitationStatus == null) 0.8f else 1f), icon = Glyphs.trash, danger = true)
                }
            } else {
                Banner(str(R.string.read_only_calendar), warning = false)
            }
        }
    }
}

@Composable
private fun Detail(icon: androidx.compose.ui.graphics.vector.ImageVector, value: String, dot: androidx.compose.ui.graphics.Color? = null) {
    val c = Brand.colors
    Row(Modifier.fillMaxWidth().padding(vertical = 7.dp), verticalAlignment = Alignment.Top) {
        Icon(icon, null, tint = c.textFaint, modifier = Modifier.size(20.dp))
        if (dot != null) Box(Modifier.padding(start = 14.dp, top = 6.dp).size(8.dp).clip(RoundedCornerShape(4.dp)).background(dot))
        Text(value, style = MaterialTheme.typography.bodyLarge, color = c.text, modifier = Modifier.padding(start = if (dot != null) 8.dp else 16.dp))
    }
}

private fun statusWord(status: String): String = when (status) {
    "Accepted" -> str(R.string.status_going)
    "Declined" -> str(R.string.status_not_going)
    "Tentative" -> str(R.string.status_maybe)
    "NeedsAction" -> str(R.string.status_no_answer)
    else -> status
}

/** A rule in words for the common cases; anything else as written. */
fun describeRule(rule: String): String {
    val parts = rule.split(';').mapNotNull { p -> p.split('=', limit = 2).takeIf { it.size == 2 }?.let { it[0].uppercase() to it[1] } }.toMap()
    val interval = parts["INTERVAL"]?.toIntOrNull() ?: 1
    val every = when (parts["FREQ"]) {
        "DAILY" -> plural(R.plurals.rule_days, interval)
        "WEEKLY" -> plural(R.plurals.rule_weeks, interval)
        "MONTHLY" -> plural(R.plurals.rule_months, interval)
        "YEARLY" -> plural(R.plurals.rule_years, interval)
        else -> return rule
    }
    val days = parts["BYDAY"]?.split(',')?.joinToString(", ") { d ->
        val name = RepeatRule.DAYS[d.takeLast(2).uppercase()]?.getDisplayName(TextStyle.SHORT_STANDALONE, Locale.getDefault()) ?: return@joinToString d
        d.dropLast(2).toIntOrNull()?.let { str(R.string.rule_nth, ordinal(it), name) } ?: name
    }?.let { list ->
        val picked = parts["BYSETPOS"]?.toIntOrNull() ?: return@let list
        str(if (',' in list) R.string.rule_nth_of else R.string.rule_nth, ordinal(picked), list)
    }
    val onDays = if (days == null) every else str(R.string.rule_on, every, days)
    val count = parts["COUNT"]?.toIntOrNull()
    val until = parts["UNTIL"]?.takeIf { it.length >= 8 }
    return when {
        count != null -> plural(R.plurals.rule_times, count, count, onDays)
        until != null -> str(R.string.rule_until, onDays, "${until.substring(6, 8)}.${until.substring(4, 6)}.${until.substring(0, 4)}")
        else -> onDays
    }
}

/** Which one of a month's (or year's) weekdays: 1 = first, -1 = last. */
private fun ordinal(n: Int): String = when (n) {
    1 -> str(R.string.nth_1)
    2 -> str(R.string.nth_2)
    3 -> str(R.string.nth_3)
    4 -> str(R.string.nth_4)
    5 -> str(R.string.nth_5)
    -1 -> str(R.string.nth_last)
    -2 -> str(R.string.nth_second_last)
    else -> if (n < 0) str(R.string.nth_other_last, -n) else str(R.string.nth_other, n)
}

fun reminderText(minutes: Int, allDay: Boolean): String = when {
    minutes == 0 -> if (allDay) str(R.string.at_midnight) else str(R.string.at_the_start)
    minutes == 10080 -> str(R.string.one_week_before)
    minutes % 1440 == 0 -> plural(R.plurals.days_before, minutes / 1440)
    minutes % 60 == 0 -> plural(R.plurals.hours_before, minutes / 60)
    else -> plural(R.plurals.minutes_before, minutes)
}
