package org.hyperstarit.twentyfourseven.ui.calendar

import org.hyperstarit.twentyfourseven.calendar.byKey
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import dagger.hilt.android.lifecycle.HiltViewModel
import java.time.LocalDate
import java.time.ZoneId
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import org.hyperstarit.twentyfourseven.calendar.CalendarPrefs
import org.hyperstarit.twentyfourseven.calendar.DateRange
import org.hyperstarit.twentyfourseven.calendar.Occurrence
import org.hyperstarit.twentyfourseven.calendar.Occurrences
import org.hyperstarit.twentyfourseven.data.db.AccountEntity
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.sync.SyncRunner
import java.time.YearMonth
import java.time.temporal.ChronoUnit
import kotlin.math.abs
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.runningFold

enum class ViewMode { MONTH, WEEK, DAY, AGENDA }

/** What the views show: every date of [range] with its appointments. */
data class Shown(val range: DateRange, val byDate: Map<LocalDate, List<Occurrence>>) {
    fun on(date: LocalDate): List<Occurrence> = byDate[date].orEmpty()
}

/**
 * The months loaded around the one on screen. The paged views have three on either side and move on
 * once the screen is more than a month from the middle, so the next two are always there already
 * and most swipes load nothing. The agenda looks further ahead.
 */
data class LoadedWindow(val middle: YearMonth, val agenda: Boolean) {
    val range: DateRange
        get() = if (agenda) DateRange(middle.minusMonths(1).atDay(1), middle.plusMonths(7).atDay(1))
        else DateRange(middle.minusMonths(3).atDay(1), middle.plusMonths(4).atDay(1))

    companion object {
        fun around(date: LocalDate, agenda: Boolean, loaded: LoadedWindow?): LoadedWindow {
            val month = YearMonth.from(date)
            val near = loaded != null && !agenda && !loaded.agenda && abs(ChronoUnit.MONTHS.between(loaded.middle, month)) <= 1
            return if (near) loaded else LoadedWindow(month, agenda)
        }
    }
}

/** A swipe updates the date, while controls also issue a new page navigation request. */
data class CalendarFocus(val date: LocalDate, val navigationId: Long = 0)

@HiltViewModel
class CalendarViewModel @Inject constructor(
    private val db: AppDatabase,
    private val systemCalendar: org.hyperstarit.twentyfourseven.system.SystemCalendar,
    private val prefs: CalendarPrefs,
    private val runner: SyncRunner,
    private val changes: org.hyperstarit.twentyfourseven.sync.LocalChanges,
    private val appScope: kotlinx.coroutines.CoroutineScope,
    private val reminderPrefs: org.hyperstarit.twentyfourseven.reminders.ReminderPrefs,
) : ViewModel() {
    /** True once: the first time the calendar shows, the app asks to show notifications. */
    fun shouldAskForNotifications(): Boolean = !reminderPrefs.askedForPermission.also { reminderPrefs.askedForPermission = true }

    val zone: ZoneId = ZoneId.systemDefault()

    var mode by mutableStateOf(ViewMode.MONTH)
        private set
    private val modeFlow = MutableStateFlow(ViewMode.MONTH)

    /** The date the views have come to rest at; "Today" sets it. */
    private val _focus = MutableStateFlow(CalendarFocus(LocalDate.now(zone)))
    val focus = _focus.asStateFlow()

    /** The date on screen: the focus, or while swiping the page passing by. The title and the
     * appointments loaded follow it, so each page can be judged without waiting for the swipe to end. */
    private val _visibleDate = MutableStateFlow(_focus.value.date)
    val visibleDate = _visibleDate.asStateFlow()

    var syncing by mutableStateOf(false)
        private set

    val accounts = db.accounts().observeAll().stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList<AccountEntity>())
    val calendars = db.calendars().observeAll().stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList<CalendarEntity>())
    val categories = db.categories().observeAll().stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())
    val hiddenCategories = prefs.hiddenCategories.stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptySet())
    val hidden = prefs.hidden.stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptySet())

    /** The dates expanded: it moves on during a swipe, before the swipe reaches its edge. */
    private val window = combine(visibleDate, modeFlow) { date, mode -> date to (mode == ViewMode.AGENDA) }
        .runningFold(null as LoadedWindow?) { loaded, (date, agenda) -> LoadedWindow.around(date, agenda, loaded) }
        .filterNotNull().map { it.range }.distinctUntilChanged()

    private val stored = combine(
        db.events().observeLive(), db.events().observeLiveOverrides(), db.calendars().observeAll(), db.categories().observeAll(), prefs.hidden,
    ) { events, overrides, calendars, categories, hidden -> Stored(events, overrides, calendars, categories, hidden) }

    private data class Stored(
        val events: List<org.hyperstarit.twentyfourseven.data.db.EventEntity>,
        val overrides: List<org.hyperstarit.twentyfourseven.data.db.OverrideEntity>,
        val calendars: List<CalendarEntity>,
        val categories: List<org.hyperstarit.twentyfourseven.data.db.CategoryEntity>,
        val hidden: Set<String>,
    )

    /** A delete the user can still undo: hidden at once, done when the undo offer runs out. */
    data class PendingDelete(val occurrence: Occurrence, val scope: org.hyperstarit.twentyfourseven.ui.editor.Scope?) {
        fun hides(o: Occurrence): Boolean {
            val series = occurrence.seriesId
            return when {
                o.accountId != occurrence.accountId -> false
                series == null -> o.eventId == occurrence.eventId
                scope == org.hyperstarit.twentyfourseven.ui.editor.Scope.ONE -> o.key == occurrence.key
                scope == org.hyperstarit.twentyfourseven.ui.editor.Scope.FOLLOWING -> o.seriesId == series && (o.recurrenceId ?: 0) >= occurrence.recurrenceId!!
                else -> o.seriesId == series
            }
        }
    }

    val pendingDelete = MutableStateFlow<PendingDelete?>(null)

    val shown = appointments(window).stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), null)

    fun appointments(window: Flow<DateRange>) = combine(stored, window, pendingDelete, prefs.hiddenCategories) { s, range, pending, hiddenCategories ->
        val list = Occurrences.build(
            s.events.map { it.data }, s.overrides.map { it.data }, s.calendars.byKey(),
            s.categories.byKey(), s.hidden, range, zone, hiddenCategories,
        ).filterNot { pending?.hides(it) == true }
        Shown(range, Occurrences.byDate(list, range, zone))
    }.flowOn(Dispatchers.Default)

    init {
        viewModelScope.launch {
            prefs.view.first()?.let { saved -> ViewMode.entries.firstOrNull { it.name == saved }?.let(::show) }
        }
    }

    fun show(mode: ViewMode) {
        // Switched in the middle of a swipe: the new view opens on the date the title shows.
        if (visibleDate.value != focus.value.date) goTo(visibleDate.value)
        this.mode = mode
        modeFlow.value = mode
        viewModelScope.launch { prefs.setView(mode.name) }
    }

    fun openDay(date: LocalDate) {
        goTo(date)
        show(ViewMode.DAY)
    }

    /** An appointment another app asked to see: its day, and itself when it is one of 24seven's. */
    data class Found(val date: LocalDate?, val occurrence: Occurrence?)

    suspend fun find(request: org.hyperstarit.twentyfourseven.system.CalendarRequest.Event): Found {
        val row = systemCalendar.find(request.rowId)
        val begin = request.begin ?: row?.start ?: return Found(null, null)
        val date = org.hyperstarit.twentyfourseven.system.CalendarIntents.dayOf(begin, row?.allDay == true, zone) ?: return Found(null, null)
        val master = row?.eventId?.let { id -> row.accountId?.let { db.events().live(it, id) } }?.data ?: return Found(date, null)
        val overrides = db.events().observeLiveOverrides().first().map { it.data }.filter { it.accountId == master.accountId && it.seriesId == master.id }
        // A hidden calendar's too: it was asked for by name.
        val there = Occurrences.build(
            listOf(master), overrides, db.calendars().observeAll().first().byKey(), db.categories().observeAll().first().byKey(),
            emptySet(), DateRange(date, date.plusDays(1)), zone,
        )
        return Found(date, there.firstOrNull { it.start == begin } ?: there.firstOrNull())
    }

    fun goTo(date: LocalDate) {
        _focus.value = CalendarFocus(date, focus.value.navigationId + 1)
        _visibleDate.value = date
    }

    fun pageSettled(date: LocalDate, navigationId: Long, view: ViewMode) {
        val current = focus.value
        if (mode == view && current.navigationId == navigationId) {
            _focus.value = current.copy(date = date)
            _visibleDate.value = date
        }
    }

    /** A page going by in a swipe that hasn't settled yet: the pager itself isn't moved by it. */
    fun pagePassing(date: LocalDate, navigationId: Long, view: ViewMode) {
        if (mode == view && focus.value.navigationId == navigationId) _visibleDate.value = date
    }

    fun today() {
        goTo(LocalDate.now(zone))
    }

    /** The ‹ › arrows: a month, a week or a day back or ahead, as the view shows. */
    fun step(forward: Boolean) {
        val d = if (forward) 1L else -1L
        val date = visibleDate.value
        val target = when (mode) {
            ViewMode.MONTH -> date.plusMonths(d)
            ViewMode.WEEK, ViewMode.AGENDA -> date.plusWeeks(d)
            ViewMode.DAY -> date.plusDays(d)
        }
        goTo(target)
    }

    fun filterCalendar(key: String, only: Boolean) {
        viewModelScope.launch { prefs.updateVisibility(false, key, calendars.value.byKey().keys, only) }
    }

    fun filterCategory(key: String, only: Boolean) {
        viewModelScope.launch { prefs.updateVisibility(true, key, categories.value.byKey().keys + Occurrences.UNCATEGORIZED, only) }
    }

    fun delete(o: Occurrence, scope: org.hyperstarit.twentyfourseven.ui.editor.Scope?) {
        commitPendingDelete()
        pendingDelete.value = PendingDelete(o, scope)
    }

    fun undoDelete() {
        pendingDelete.value = null
    }

    /** The undo offer ran out (or another delete came): now it really goes. */
    fun commitPendingDelete() {
        val p = pendingDelete.value ?: return
        pendingDelete.value = null
        viewModelScope.launch { perform(p) }
    }

    fun respond(o: Occurrence, status: String) {
        viewModelScope.launch { changes.respond(o.accountId, o.seriesId ?: o.eventId, status) }
    }

    private suspend fun perform(p: PendingDelete) {
        val o = p.occurrence
        val series = o.seriesId
        when {
            series == null -> changes.deleteEvent(o.accountId, o.eventId)
            p.scope == org.hyperstarit.twentyfourseven.ui.editor.Scope.ONE -> changes.deleteOccurrence(o.accountId, series, o.recurrenceId!!)
            p.scope == org.hyperstarit.twentyfourseven.ui.editor.Scope.FOLLOWING -> changes.deleteFollowing(o.accountId, series, o.recurrenceId!!)
            else -> changes.deleteEvent(o.accountId, series)
        }
    }

    override fun onCleared() {
        // Leaving with an undo still on offer: the delete stands (the app scope outlives this screen).
        pendingDelete.value?.let { p -> appScope.launch { perform(p) } }
    }

    fun syncNow() {
        if (syncing) return
        syncing = true
        viewModelScope.launch {
            try { runner.syncAll() } finally { syncing = false }
        }
    }

}
