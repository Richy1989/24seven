package org.hyperstarit.twentyfourseven.reminders

import android.app.AlarmManager
import android.app.NotificationManager
import android.content.Context
import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import java.time.Clock
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.data.db.EventData
import org.hyperstarit.twentyfourseven.data.db.EventEntity
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.Reminder
import org.hyperstarit.twentyfourseven.data.db.TaskData
import org.hyperstarit.twentyfourseven.data.db.TaskEntity
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
// A plain Application: the real one reschedules reminders on start, in the background, writing the
// same prefs and alarms as the test (that race made this test fail now and then on CI).
@Config(sdk = [35], application = android.app.Application::class)
class ReminderSchedulerTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private lateinit var db: AppDatabase
    private lateinit var prefs: ReminderPrefs
    private lateinit var scheduler: ReminderScheduler
    private val allAlarms get() = shadowOf(context.getSystemService(AlarmManager::class.java)).scheduledAlarms
    private fun actionOf(a: org.robolectric.shadows.ShadowAlarmManager.ScheduledAlarm) = shadowOf(a.operation).savedIntent.action
    /** Without the daily look at the alarms, which is always set. */
    private val alarms get() = allAlarms.filter { actionOf(it) != ReminderReceiver.ACTION_REFRESH }
    // A fixed moment (the one a CI run once failed at), so no test depends on the wall clock.
    private val now = java.time.Instant.parse("2026-11-25T20:55:44.551Z").toEpochMilli()
    private val clock = Clock.fixed(java.time.Instant.ofEpochMilli(now), java.time.ZoneOffset.UTC)

    @Before
    fun setUp() = runBlocking {
        db = Room.inMemoryDatabaseBuilder(context, AppDatabase::class.java).allowMainThreadQueries().build()
        prefs = ReminderPrefs(context)
        // Each test states the prefs it starts from: an earlier test's asynchronous write (turned
        // off, then on again) can still be on its way to the file when this one loads it.
        prefs.enabled = true
        prefs.scheduled = emptySet()
        prefs.kept = emptySet()
        prefs.snoozed().forEach { prefs.forgetSnoozed(it.first.key) }
        prefs.briefingOn = false
        prefs.briefingShown = null
        prefs.pruneKeptLater(emptySet(), 0)
        scheduler = ReminderScheduler(context, db, prefs, clock)
        ReminderReceiver.createChannel(context)
        db.calendars().upsert(listOf(CalendarEntity("cal", "a", "P", null, null, null, emptyList(), false, 0, "1")))
    }

    @After
    fun tearDown() = db.close()

    private suspend fun event(id: String, startsIn: Long, reminders: List<Reminder>, rule: String? = null) = db.events().upsert(
        listOf(
            EventEntity(
                EventData(
                    id, "a", "cal", id, null, null, null, null, now + startsIn, now + startsIn + 3_600_000, false, "UTC", rule,
                    emptyList(), reminders, emptyList(), null, null, "1",
                ),
            ),
        ),
    )

    @Test
    fun upcomingReminders_GetExactAlarms_AndGoneOnesAreCancelled() = runBlocking {
        event("a", 2 * 3_600_000L, listOf(Reminder(10, "WebPush"), Reminder(30, "Email")))
        event("b", 3 * 3_600_000L, listOf(Reminder(5, "WebPush")))
        scheduler.reschedule()
        assertEquals(2, alarms.size)
        assertEquals(now + 2 * 3_600_000L - 10 * 60_000L, alarms.minOf { it.triggerAtTime })

        db.events().deleteServer("a", listOf("b"))
        scheduler.reschedule()
        assertEquals(1, alarms.size)
    }

    @Test
    fun aRepeatingSeries_IsSetForTheComingDays_Only() = runBlocking {
        event("daily", 3_600_000L, listOf(Reminder(0, "WebPush")), rule = "FREQ=DAILY")
        scheduler.reschedule()
        assertEquals(ReminderScheduler.HORIZON_DAYS.toInt(), alarms.size) // today's and the next days' up to the horizon
    }

    @Test
    fun turnedOff_NothingRings() = runBlocking {
        event("a", 3_600_000L, listOf(Reminder(10, "WebPush")))
        prefs.enabled = false
        scheduler.reschedule()
        assertEquals(0, alarms.size)
        prefs.enabled = true
    }

    @Test
    fun oneThatAlreadyRang_IsNotSetAgain() = runBlocking {
        event("a", 3_600_000L, listOf(Reminder(10, "WebPush")))
        scheduler.reschedule()
        if (prefs.scheduled.isEmpty()) {
            throw AssertionError(
                "DIAG nothing scheduled: enabled=${prefs.enabled} fired=${prefs.fired()} events=${db.events().observeLive().first().map { it.data.id to it.data.start }} " +
                    "calendars=${db.calendars().observeAll().first().map { it.id }} zone=${java.time.ZoneId.systemDefault()} alarms=${alarms.size}",
            )
        }
        prefs.markFired(prefs.scheduled.single(), now)
        scheduler.reschedule()
        assertEquals(0, alarms.size)
    }

    private val notifications get() = shadowOf(context.getSystemService(NotificationManager::class.java)).allNotifications

    private suspend fun keptTask(due: Long, status: String = "NeedsAction") {
        db.tasks().upsert(listOf(TaskEntity(TaskData("t", "a", "cal", "Taxes", null, due, false, "UTC", status, null, "high", null, 0, emptyList(), "1"))))
        db.keptTasks().set("a", "t", true)
    }

    @Test
    fun keptTask_ShowsOnItsDay_ComesBackAfterASwipe_AndGoesWhenDone() = runBlocking {
        keptTask(now - 3_600_000L) // due an hour ago, today
        scheduler.reschedule()
        assertEquals(1, notifications.size)
        assertEquals(0, alarms.size)

        prefs.setKeptLater("k:a:t", now + 30 * 60_000L) // swiped away
        KeptTaskNotifications.cancel(context, "k:a:t")
        scheduler.reschedule()
        assertEquals(0, notifications.size)
        assertEquals(now + 30 * 60_000L, alarms.single().triggerAtTime)

        keptTask(now - 3_600_000L, status = "Completed")
        scheduler.reschedule()
        assertEquals(0, notifications.size)
        assertEquals(0, alarms.size)
    }

    @Test
    fun keptTask_DueLater_WaitsForItsTime_AndUnmarked_IsLetGo() = runBlocking {
        keptTask(now + 2 * 86_400_000L)
        scheduler.reschedule()
        assertEquals(0, notifications.size)
        assertEquals(now + 2 * 86_400_000L, alarms.single().triggerAtTime)

        db.keptTasks().set("a", "t", false)
        scheduler.reschedule()
        assertEquals(0, alarms.size)
    }

    @Test
    fun briefing_On_SetsItsDailyAlarm_Off_CancelsIt() = runBlocking {
        prefs.briefingOn = true
        prefs.briefingTime = java.time.LocalTime.of(6, 30)
        scheduler.reschedule()
        assertEquals(1, alarms.size)
        prefs.briefingOn = false
        scheduler.reschedule()
        assertEquals(0, alarms.size)
    }

    /** The receiver as Android runs it, with this test's parts in place of Hilt's. */
    private fun receiver(at: Clock) = ReminderReceiver().also { r ->
        r.javaClass.superclass.getDeclaredField("injected").apply { isAccessible = true }.setBoolean(r, true)
        r.prefs = prefs
        r.changes = org.hyperstarit.twentyfourseven.sync.LocalChanges(db, at) {}
        r.briefings = org.hyperstarit.twentyfourseven.briefing.Briefings(db)
        r.clock = at
        r.scheduler = ReminderScheduler(context, db, prefs, at)
        r.scope = kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.Dispatchers.Unconfined)
    }

    /** Delivers what an alarm or a button carries to the receiver, at the moment [at]; waits until [done]. */
    private fun deliver(sent: android.content.Intent, at: Long, done: () -> Boolean) {
        val receiver = receiver(Clock.fixed(java.time.Instant.ofEpochMilli(at), java.time.ZoneOffset.UTC))
        val filter = android.content.IntentFilter(sent.action).apply { addDataScheme(sent.data!!.scheme!!) }
        context.registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED)
        context.sendBroadcast(android.content.Intent(sent.action, sent.data).putExtras(sent.extras ?: android.os.Bundle()))
        val until = System.currentTimeMillis() + 5_000
        while (!done() && System.currentTimeMillis() < until) {
            shadowOf(android.os.Looper.getMainLooper()).idle()
            Thread.sleep(20)
        }
        context.unregisterReceiver(receiver)
        assertEquals("${sent.action} did what it should", true, done())
    }

    /** Fires the only alarm set (of [action]) at its time; the notification it is for comes up. */
    private fun fireAlarm(action: String? = null) {
        val alarm = alarms.single { action == null || actionOf(it) == action }
        val sent = shadowOf(alarm.operation).savedIntent
        val at = alarm.triggerAtTime
        context.getSystemService(AlarmManager::class.java).cancel(alarm.operation!!)
        deliver(sent, at) { notifications.isNotEmpty() }
    }

    private fun press(button: String, at: Long = now, done: () -> Boolean) {
        val action = notifications.single().actions.single { it.title.toString().startsWith(button) }
        deliver(shadowOf(action.actionIntent).savedIntent, at, done)
    }

    /** What a restart of the phone does: every alarm is gone. */
    private fun restart() = allAlarms.toList().forEach { context.getSystemService(AlarmManager::class.java).cancel(it.operation!!) }

    @Test
    fun keptTask_ComesUp_WhenItsAlarmFires() = runBlocking {
        keptTask(now + 2 * 86_400_000L)
        scheduler.reschedule()
        assertEquals(0, notifications.size)
        fireAlarm()
        assertEquals(1, notifications.size)
    }

    @Test
    fun keptTask_ComesBack_WhenItsSnoozeIsOver() = runBlocking {
        keptTask(now - 3_600_000L)
        prefs.setKeptLater("k:a:t", now + 30 * 60_000L)
        scheduler.reschedule()
        assertEquals(0, notifications.size)
        fireAlarm()
        assertEquals(1, notifications.size)
    }

    @Test
    fun aReminder_Rings_AndSnoozed_RingsAgain_AlsoAfterARestart() = runBlocking {
        event("a", 3_600_000L, listOf(Reminder(10, "WebPush")))
        scheduler.reschedule()
        val rang = alarms.single().triggerAtTime
        fireAlarm()
        assertEquals("a", notifications.single().extras.getString("android.title"))

        press("Snooze", rang) { notifications.isEmpty() && alarms.isNotEmpty() }
        assertEquals(rang + 10 * 60_000L, alarms.single().triggerAtTime)
        restart()
        ReminderScheduler(context, db, prefs, Clock.fixed(java.time.Instant.ofEpochMilli(rang + 60_000), java.time.ZoneOffset.UTC)).reschedule()
        assertEquals(rang + 10 * 60_000L, alarms.single().triggerAtTime)
        fireAlarm()
        assertEquals("a", notifications.single().extras.getString("android.title"))
        // Rung: nothing brings it back.
        ReminderScheduler(context, db, prefs, Clock.fixed(java.time.Instant.ofEpochMilli(rang + 11 * 60_000), java.time.ZoneOffset.UTC)).reschedule()
        assertEquals(0, alarms.size)
    }

    @Test
    fun aSnoozedReminder_IsLetGo_WhenItsAppointmentIsDeleted() = runBlocking {
        event("a", 3_600_000L, listOf(Reminder(10, "WebPush")))
        scheduler.reschedule()
        val rang = alarms.single().triggerAtTime
        fireAlarm()
        press("Snooze", rang) { notifications.isEmpty() && alarms.isNotEmpty() }
        db.events().deleteServer("a", listOf("a"))
        ReminderScheduler(context, db, prefs, Clock.fixed(java.time.Instant.ofEpochMilli(rang + 60_000), java.time.ZoneOffset.UTC)).reschedule()
        assertEquals(0, alarms.size)
    }

    @Test
    fun anOccurrencePostponed_AfterItRang_RingsAgain() = runBlocking {
        event("s", 3_600_000L, listOf(Reminder(10, "WebPush")), rule = "FREQ=DAILY;COUNT=1")
        scheduler.reschedule()
        val rang = alarms.single().triggerAtTime
        fireAlarm()
        val later = now + 5 * 3_600_000L
        db.events().upsert(listOf(db.events().server("a", "s")!!.let { it.copy(data = it.data.copy(exDates = listOf(now + 3_600_000L))) }))
        db.events().insertOverrides(
            listOf(
                org.hyperstarit.twentyfourseven.data.db.OverrideEntity(
                    org.hyperstarit.twentyfourseven.data.db.OverrideData("o", "a", "s", now + 3_600_000L, "s", null, null, null, later, later + 3_600_000L, false, "UTC", listOf(Reminder(10, "WebPush"))),
                ),
            ),
        )
        ReminderScheduler(context, db, prefs, Clock.fixed(java.time.Instant.ofEpochMilli(rang + 60_000), java.time.ZoneOffset.UTC)).reschedule()
        assertEquals(later - 10 * 60_000L, alarms.single().triggerAtTime)
    }

    @Test
    fun aReminderWeeksAhead_IsSet() = runBlocking {
        val day = 86_400_000L
        event("trip", 30 * day, listOf(Reminder(28 * 24 * 60, "WebPush"))) // four weeks before: in two days
        event("yearly", -335 * day, listOf(Reminder(28 * 24 * 60, "WebPush")), rule = "FREQ=YEARLY")
        scheduler.reschedule()
        assertEquals(listOf(now + 2 * day, now + 2 * day), alarms.map { it.triggerAtTime })
    }

    @Test
    fun withoutAnySync_TheAlarmsMoveOn_OnceADay() = runBlocking {
        event("daily", 3_600_000L, listOf(Reminder(0, "WebPush")), rule = "FREQ=DAILY")
        scheduler.reschedule()
        val last = alarms.maxOf { it.triggerAtTime }
        val refresh = allAlarms.single { actionOf(it) == ReminderReceiver.ACTION_REFRESH }
        val zone = java.time.ZoneId.systemDefault()
        assertEquals(java.time.LocalDate.now(clock.withZone(zone)).plusDays(1), java.time.Instant.ofEpochMilli(refresh.triggerAtTime).atZone(zone).toLocalDate())
        deliver(shadowOf(refresh.operation).savedIntent, refresh.triggerAtTime) { alarms.maxOf { it.triggerAtTime } == last + 86_400_000L }
    }

    @Test
    fun theBriefing_ComesUp_AndTomorrowsIsSet() = runBlocking {
        event("a", 3_600_000L, emptyList())
        prefs.briefingOn = true
        val zone = java.time.ZoneId.systemDefault()
        prefs.briefingTime = java.time.Instant.ofEpochMilli(now + 30 * 60_000L).atZone(zone).toLocalTime().withSecond(0).withNano(0)
        scheduler.reschedule()
        val first = alarms.single().triggerAtTime
        // The briefing reads the day it fires on by the phone's own calendar.
        fireBriefing(first)
        assertEquals(first + 86_400_000L, alarms.single().triggerAtTime)
    }

    private fun fireBriefing(at: Long) {
        val alarm = alarms.single { actionOf(it) == ReminderReceiver.ACTION_BRIEFING }
        val sent = shadowOf(alarm.operation).savedIntent
        deliver(sent, at) { notifications.isNotEmpty() && alarms.singleOrNull()?.let { it.triggerAtTime > at } == true }
        assertEquals("Today's briefing", notifications.single().extras.getString("android.title"))
    }

    @Test
    fun tasks_Ring_AndDone_TicksThemOff() = runBlocking {
        db.tasks().upsert(listOf(TaskEntity(TaskData("t", "a", "cal", "Taxes", null, now + 3_600_000L, false, "UTC", "NeedsAction", null, null, null, 0, listOf(Reminder(10, "WebPush")), "1"))))
        scheduler.reschedule()
        fireAlarm()
        press("Done") { notifications.isEmpty() && runBlocking { db.tasks().live("a", "t")!!.data.status == "Completed" } }
    }

    @Test
    fun aKeptTask_SwipedAwayOrSnoozed_IsSetToComeBack_AndDone_EndsIt() = runBlocking {
        keptTask(now - 3_600_000L)
        scheduler.reschedule()
        deliver(shadowOf(notifications.single().deleteIntent).savedIntent, now) { notifications.isEmpty() && alarms.isNotEmpty() }
        assertEquals(now + 30 * 60_000L, alarms.single().triggerAtTime)
        fireAlarm()
        press("Done", now + 30 * 60_000L) { notifications.isEmpty() && runBlocking { db.tasks().live("a", "t")!!.data.status == "Completed" } }
    }
}
