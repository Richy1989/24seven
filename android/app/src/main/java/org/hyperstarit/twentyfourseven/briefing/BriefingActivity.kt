package org.hyperstarit.twentyfourseven.briefing

import android.app.KeyguardManager
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.media.AudioAttributes
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.background
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.lifecycle.lifecycleScope
import dagger.hilt.android.AndroidEntryPoint
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import javax.inject.Inject
import kotlinx.coroutines.launch
import org.hyperstarit.twentyfourseven.MainActivity
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.data.db.TaskData
import org.hyperstarit.twentyfourseven.str
import org.hyperstarit.twentyfourseven.ui.calendar.Formats
import org.hyperstarit.twentyfourseven.ui.calendar.parseColor
import org.hyperstarit.twentyfourseven.ui.calendar.rememberFormats
import org.hyperstarit.twentyfourseven.ui.theme.AmbientBackground
import org.hyperstarit.twentyfourseven.ui.theme.AppTheme
import org.hyperstarit.twentyfourseven.ui.theme.AppearancePrefs
import org.hyperstarit.twentyfourseven.ui.theme.Brand
import org.hyperstarit.twentyfourseven.ui.theme.BrandMark
import org.hyperstarit.twentyfourseven.ui.theme.GhostButton
import org.hyperstarit.twentyfourseven.ui.theme.Panel
import org.hyperstarit.twentyfourseven.ui.theme.PrimaryButton
import org.hyperstarit.twentyfourseven.ui.theme.SectionLabel

/**
 * "Today's briefing" over the lock screen. Started by the briefing notification's full-screen
 * intent while the phone is locked — without turning the screen on, so it waits for the first
 * look at the phone — or by tapping the notification. Dismiss takes it and the notification down.
 */
@AndroidEntryPoint
class BriefingActivity : ComponentActivity() {
    @Inject lateinit var briefings: Briefings
    @Inject lateinit var appearance: AppearancePrefs

    private val briefing = mutableStateOf<Briefing?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setShowWhenLocked(true)
        setTurnScreenOn(false)
        enableEdgeToEdge()
        load()
        setContent {
            val choice by appearance.theme.collectAsState()
            val palette = choice.palette(isSystemInDarkTheme())
            LaunchedEffect(palette.isDark) {
                val transparent = android.graphics.Color.TRANSPARENT
                val style = if (palette.isDark) SystemBarStyle.dark(transparent) else SystemBarStyle.light(transparent, transparent)
                enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
            }
            AppTheme(palette) {
                AmbientBackground {
                    briefing.value?.let { BriefingScreen(it, onDismiss = ::dismiss, onOpen = ::openCalendar) }
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        load()
    }

    override fun onResume() {
        super.onResume()
        // Taken down meanwhile (swiped from the shade): yesterday's screen isn't left on the lock screen.
        if (briefing.value != null && !BriefingNotification.isShowing(this)) finish()
    }

    private fun load() {
        lifecycleScope.launch { briefing.value = briefings.of(LocalDate.now(ZoneId.systemDefault())) }
    }

    private fun dismiss() {
        BriefingNotification.cancel(this)
        finish()
    }

    /** Unlocks first: the calendar never shows over the lock screen. */
    private fun openCalendar() {
        val open = {
            BriefingNotification.cancel(this)
            startActivity(
                Intent(this, MainActivity::class.java)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
                    .putExtra(MainActivity.EXTRA_DATE, (briefing.value?.date ?: LocalDate.now()).toString()),
            )
            finish()
        }
        val keyguard = getSystemService(KeyguardManager::class.java)
        if (!keyguard.isKeyguardLocked) {
            open()
        } else {
            keyguard.requestDismissKeyguard(this, object : KeyguardManager.KeyguardDismissCallback() {
                override fun onDismissSucceeded() = open()
            })
        }
    }
}

@Composable
private fun BriefingScreen(b: Briefing, onDismiss: () -> Unit, onOpen: () -> Unit) {
    val c = Brand.colors
    val formats = rememberFormats()
    Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 20.dp)) {
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(top = 28.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                BrandMark(28.dp)
                Spacer(Modifier.width(10.dp))
                SectionLabel(str(R.string.briefing))
            }
            Text(formats.longDate(b.date), style = MaterialTheme.typography.headlineMedium, color = c.text, modifier = Modifier.padding(top = 6.dp, bottom = 8.dp))
            if (b.isEmpty) Text(str(R.string.briefing_empty), color = c.textDim)
            if (b.allDay.isNotEmpty()) {
                SectionLabel(str(R.string.all_day), Modifier.padding(start = 4.dp, top = 6.dp))
                Panel(padding = 12.dp) { b.allDay.forEach { Line(parseColor(it.color) ?: c.accent, it.title, null, it.location) } }
            }
            if (b.appointments.isNotEmpty()) {
                SectionLabel(str(R.string.appointments), Modifier.padding(start = 4.dp, top = 6.dp))
                Panel(padding = 12.dp) { b.appointments.forEach { Line(parseColor(it.color) ?: c.accent, it.title, formats.time(it.start), it.location) } }
            }
            if (b.tasks.isNotEmpty()) {
                SectionLabel(str(R.string.tasks), Modifier.padding(start = 4.dp, top = 6.dp))
                Panel(padding = 12.dp) { b.tasks.forEach { t -> TaskLine(t, b.date, formats) } }
            }
        }
        Column(Modifier.padding(bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            PrimaryButton(str(R.string.dismiss), onDismiss, Modifier.fillMaxWidth())
            GhostButton(str(R.string.open_calendar), onOpen, Modifier.fillMaxWidth())
        }
    }
}

@Composable
private fun Line(dot: androidx.compose.ui.graphics.Color, title: String, time: String?, detail: String?) {
    val c = Brand.colors
    Row(Modifier.fillMaxWidth().padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(10.dp).clip(CircleShape).background(dot))
        Spacer(Modifier.width(12.dp))
        if (time != null) {
            Text(time, style = MaterialTheme.typography.bodyMedium, color = c.textDim, modifier = Modifier.widthIn(min = 64.dp).padding(end = 10.dp))
        }
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyLarge, color = c.text, maxLines = 2, overflow = TextOverflow.Ellipsis)
            detail?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = c.textDim, maxLines = 1, overflow = TextOverflow.Ellipsis) }
        }
    }
}

@Composable
private fun TaskLine(t: TaskData, today: LocalDate, formats: Formats) {
    val c = Brand.colors
    val due = BriefingPlanner.dueDate(t, formats.zone)!!
    val text = when {
        due.isBefore(today) -> str(R.string.overdue_since, formats.shortDay(due))
        t.dueAllDay -> str(R.string.due_today)
        else -> str(R.string.due_at, formats.time(t.due!!))
    }
    Row(Modifier.fillMaxWidth().padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(10.dp).clip(CircleShape).background(if (t.priority == "high") c.danger else c.textFaint))
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(t.title, style = MaterialTheme.typography.bodyLarge, color = c.text, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(text, style = MaterialTheme.typography.bodySmall, color = if (due.isBefore(today)) c.dangerInk else c.textDim)
        }
    }
}

/** The briefing's notification: silent, high importance (full-screen needs it), opening [BriefingActivity]. */
object BriefingNotification {
    const val CHANNEL = "briefing"
    private const val ID = 0x24B1

    fun createChannel(context: Context) {
        val channel = NotificationChannel(CHANNEL, str(R.string.briefing), NotificationManager.IMPORTANCE_HIGH).apply {
            description = str(R.string.channel_briefing_hint)
            // It waits on the lock screen; it never makes a sound (it may fire at midnight).
            setSound(null, null as AudioAttributes?)
            enableVibration(false)
        }
        context.getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    fun show(context: Context, b: Briefing) {
        val manager = NotificationManagerCompat.from(context)
        if (!manager.areNotificationsEnabled()) return
        val screen = PendingIntent.getActivity(
            context, ID, Intent(context, BriefingActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val lines = NotificationCompat.InboxStyle()
        (b.allDay.map { it.title } + b.appointments.map { it.title } + b.tasks.map { it.title }).take(6).forEach { lines.addLine(it) }
        val builder = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(str(R.string.briefing))
            .setContentText(b.summary())
            .setStyle(lines)
            .setCategory(NotificationCompat.CATEGORY_EVENT)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setOnlyAlertOnce(true)
            .setContentIntent(screen)
            .setFullScreenIntent(screen, true)
            .setWhen(Instant.now().toEpochMilli())
        try {
            manager.notify(ID, builder.build())
        } catch (_: SecurityException) {
            // The permission was taken back between the check and now: nothing to show.
        }
    }

    fun isShowing(context: Context) = context.getSystemService(NotificationManager::class.java).activeNotifications.any { it.id == ID }

    fun cancel(context: Context) = NotificationManagerCompat.from(context).cancel(ID)

    /** Android 14+ lets the user withhold full-screen notifications; then it is a plain notification. */
    fun canShowFullScreen(context: Context) = context.getSystemService(NotificationManager::class.java).canUseFullScreenIntent()
}
