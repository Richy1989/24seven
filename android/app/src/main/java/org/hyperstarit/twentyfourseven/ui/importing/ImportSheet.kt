package org.hyperstarit.twentyfourseven.ui.importing

import android.content.Context
import android.net.Uri
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.hilt.lifecycle.viewmodel.compose.hiltViewModel
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.ByteArrayOutputStream
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.hyperstarit.twentyfourseven.calendar.Recurrence
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.data.db.scopedKey
import org.hyperstarit.twentyfourseven.importing.IcsImport
import org.hyperstarit.twentyfourseven.sync.LocalChanges
import org.hyperstarit.twentyfourseven.ui.calendar.Formats
import org.hyperstarit.twentyfourseven.ui.calendar.describeRule
import org.hyperstarit.twentyfourseven.ui.calendar.parseColor
import org.hyperstarit.twentyfourseven.ui.calendar.rememberFormats
import org.hyperstarit.twentyfourseven.ui.editor.ChoiceChip
import org.hyperstarit.twentyfourseven.ui.theme.Banner
import org.hyperstarit.twentyfourseven.ui.theme.Brand
import org.hyperstarit.twentyfourseven.ui.theme.FormRow
import org.hyperstarit.twentyfourseven.ui.theme.Glyphs
import org.hyperstarit.twentyfourseven.ui.theme.Hairline
import org.hyperstarit.twentyfourseven.ui.theme.PrimaryButton
import org.hyperstarit.twentyfourseven.ui.theme.RoundIconButton

/** A calendar file to take in: opened or shared as a file, or shared as text. */
sealed interface ImportSource {
    data class File(val uri: Uri) : ImportSource
    data class Text(val text: String) : ImportSource
}

@HiltViewModel
class ImportViewModel @Inject constructor(
    @ApplicationContext private val context: Context,
    private val db: AppDatabase,
    private val changes: LocalChanges,
) : ViewModel() {
    var parsed by mutableStateOf<IcsImport.Parsed?>(null)
        private set
    var calendars by mutableStateOf<List<CalendarEntity>>(emptyList())
        private set
    var selected by mutableStateOf<CalendarEntity?>(null)
    var busy by mutableStateOf(false)
        private set
    var failed by mutableStateOf(false)
        private set
    private var reading: kotlinx.coroutines.Job? = null

    fun open(source: ImportSource) {
        if (busy) return
        failed = false
        parsed = null // read again, though it is the same address: the file may have changed
        reading?.cancel()
        reading = viewModelScope.launch {
            val p = withContext(Dispatchers.IO) {
                runCatching { read(source)?.let { IcsImport.parse(it) } ?: IcsImport.Parsed(emptyList(), emptyList(), "The file is too large (over 5 MB).") }
                    .getOrElse { IcsImport.Parsed(emptyList(), emptyList(), "The file couldn't be read.") }
            }
            // Followed, not read once: right after signing in, the first sync is still bringing the calendars.
            db.calendars().observeAll().collect { all ->
                calendars = all.filter { !it.readOnly && ((p.events.isNotEmpty() && it.allowsEvents) || (p.tasks.isNotEmpty() && it.allowsTasks)) }
                selected = selected?.let { was -> calendars.firstOrNull { it.accountId == was.accountId && it.id == was.id } }
                    ?: calendars.firstOrNull { (p.events.isEmpty() || it.allowsEvents) && (p.tasks.isEmpty() || it.allowsTasks) } ?: calendars.firstOrNull()
                parsed = p
            }
        }
    }

    /** The text of [source]; null when it is over the limit. */
    private fun read(source: ImportSource): String? = when (source) {
        is ImportSource.Text -> source.text.takeIf { it.length <= IcsImport.MAX_BYTES }
        is ImportSource.File -> context.contentResolver.openInputStream(source.uri)!!.use { input ->
            val out = ByteArrayOutputStream()
            val buf = ByteArray(64 * 1024)
            while (true) {
                val n = input.read(buf)
                if (n < 0) break
                out.write(buf, 0, n)
                if (out.size() > IcsImport.MAX_BYTES) return null
            }
            IcsImport.decode(out.toByteArray())
        }
    }

    /** Adds them; [done] gets how many and the first appointment's date (to open the calendar on). */
    fun import(done: (Int, LocalDate?) -> Unit) {
        val p = parsed ?: return
        val calendar = selected ?: return
        if (busy) return
        busy = true
        viewModelScope.launch {
            val kind = db.accounts().observeAll().first().firstOrNull { it.id == calendar.accountId }?.kind
            val n = runCatching { IcsImport.import(p, calendar, kind.orEmpty(), changes) }.getOrNull()
            busy = false
            if (n == null) {
                failed = true
                return@launch
            }
            val first = if (calendar.allowsEvents) p.events.minByOrNull { it.event.start }?.event?.let { dateOf(it.start, it.allDay) } else null
            done(n, first)
        }
    }
}

private fun dateOf(millis: Long, allDay: Boolean): LocalDate =
    if (allDay) Recurrence.dateOf(millis) else Instant.ofEpochMilli(millis).atZone(ZoneId.systemDefault()).toLocalDate()

/** What a calendar file holds, which calendar it goes to, and "Add". */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ImportSheet(source: ImportSource, onClose: () -> Unit, onImported: (Int, LocalDate?) -> Unit, viewModel: ImportViewModel = hiltViewModel()) {
    LaunchedEffect(source) { viewModel.open(source) }
    val c = Brand.colors
    val formats = rememberFormats()
    val p = viewModel.parsed
    ModalBottomSheet(
        onDismissRequest = onClose,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = c.surface,
        dragHandle = null,
    ) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
            Text("Add to calendar", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium, color = c.text)
            RoundIconButton(Glyphs.close, "Cancel", onClose)
        }
        Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(horizontal = 12.dp)) {
            when {
                p == null -> Text("Reading…", color = c.textDim, modifier = Modifier.padding(12.dp))
                p.problem != null -> Banner(p.problem, Modifier.padding(4.dp))
                viewModel.calendars.isEmpty() -> Banner("None of your calendars can take these — add an account with a calendar you can write to.", Modifier.padding(4.dp))
                else -> {
                    val calendar = viewModel.selected
                    FormRow(Glyphs.calendar) {
                        ChoiceChip(
                            calendar?.name ?: "Calendar", viewModel.calendars.map { scopedKey(it.accountId, it.id) to it.name },
                            { key -> viewModel.selected = viewModel.calendars.firstOrNull { scopedKey(it.accountId, it.id) == key } },
                            dots = viewModel.calendars.associate { scopedKey(it.accountId, it.id) to (parseColor(it.color) ?: c.accent) },
                            selected = calendar?.let { scopedKey(it.accountId, it.id) },
                        )
                    }
                    if (viewModel.failed) Banner("These couldn't be added. Nothing was changed.", Modifier.padding(4.dp))
                    if (p.more) Banner("This file holds more than ${IcsImport.MAX_ITEMS} entries: only the first ${IcsImport.MAX_ITEMS} are added.", Modifier.padding(4.dp))
                    if (calendar != null && p.events.isNotEmpty() && !calendar.allowsEvents) {
                        Banner("This calendar takes no appointments: only the tasks are added.", Modifier.padding(4.dp))
                    }
                    if (calendar != null && p.tasks.isNotEmpty() && !calendar.allowsTasks) {
                        Banner("This calendar takes no tasks: only the appointments are added.", Modifier.padding(4.dp))
                    }
                    Hairline()
                    val shown = 50
                    p.events.sortedBy { it.event.start }.take(shown).forEach { s -> EventLine(s.event, formats) }
                    p.tasks.take((shown - p.events.size).coerceAtLeast(0)).forEach { t ->
                        FormRow(Glyphs.tasks) {
                            Column(Modifier.weight(1f)) {
                                Text(t.task.title.ifBlank { "(no title)" }, color = c.text, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                t.task.due?.let { Text("Due ${formats.shortDay(dateOf(it, t.task.dueAllDay))}", style = MaterialTheme.typography.bodySmall, color = c.textDim) }
                            }
                        }
                    }
                    val more = p.events.size + p.tasks.size - shown
                    if (more > 0) Text("and $more more", color = c.textDim, modifier = Modifier.padding(12.dp))
                    Text(
                        "Guests aren't copied: nobody is invited or told.", style = MaterialTheme.typography.bodySmall,
                        color = c.textFaint, modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                    )
                }
            }
        }
        Hairline()
        Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), horizontalArrangement = Arrangement.End) {
            val count = p?.let { (if (viewModel.selected?.allowsEvents != false) it.events.size else 0) + (if (viewModel.selected?.allowsTasks != false) it.tasks.size else 0) } ?: 0
            Spacer(Modifier.weight(1f))
            PrimaryButton(
                if (count == 1) "Add" else "Add $count", { viewModel.import(onImported) },
                enabled = p?.problem == null && viewModel.selected != null && count > 0, loading = viewModel.busy,
            )
        }
    }
}

@Composable
private fun EventLine(e: org.hyperstarit.twentyfourseven.data.db.EventData, formats: Formats) {
    val c = Brand.colors
    val start = dateOf(e.start, e.allDay)
    val `when` = buildString {
        append(formats.shortDay(start))
        when {
            e.allDay -> e.end?.let(Recurrence::dateOf)?.takeIf { it != start }?.let { append(" – ").append(formats.shortDay(it)) }
            else -> {
                append(", ").append(formats.time(e.start))
                e.end?.let { append(" – ").append(formats.time(it)) }
            }
        }
    }
    FormRow(Glyphs.calendar) {
        Column(Modifier.weight(1f)) {
            Text(e.title.ifBlank { "(no title)" }, color = c.text, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(`when`, style = MaterialTheme.typography.bodySmall, color = c.textDim)
            e.recurrence?.let { Text(describeRule(it), style = MaterialTheme.typography.bodySmall, color = c.textDim) }
            e.location?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = c.textFaint, maxLines = 1, overflow = TextOverflow.Ellipsis) }
        }
    }
}
