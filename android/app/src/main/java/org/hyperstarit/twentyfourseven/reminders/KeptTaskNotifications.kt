package org.hyperstarit.twentyfourseven.reminders

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.text.format.DateUtils
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.net.toUri
import java.time.Instant
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import org.hyperstarit.twentyfourseven.MainActivity
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.str

/**
 * The notification of a kept task ("Keep reminding me"): on its own channel, ongoing (not cleared
 * with the rest), and swiping it away or snoozing it brings it back [AGAIN_MINUTES] later
 * ([ReminderReceiver.ACTION_KEPT_LATER] → [ReminderPrefs.setKeptLater]); Done ticks the task off.
 */
object KeptTaskNotifications {
    const val CHANNEL = "important_tasks"
    const val AGAIN_MINUTES = 30

    fun id(key: String) = key.hashCode()

    fun createChannel(context: Context) {
        val channel = NotificationChannel(CHANNEL, str(R.string.channel_important), NotificationManager.IMPORTANCE_HIGH).apply {
            description = str(R.string.channel_important_hint)
        }
        context.getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    /** Puts [k] up, or refreshes its text without a sound when it is already showing. */
    fun show(context: Context, k: KeptTask, now: Long) {
        val manager = NotificationManagerCompat.from(context)
        if (!manager.areNotificationsEnabled()) return
        val id = id(k.key)
        val today = Instant.ofEpochMilli(now).atZone(k.zone).toLocalDate()
        val text = if (today.isAfter(k.dueDate)) {
            str(R.string.overdue_since, k.dueDate.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
        } else {
            if (k.allDay) str(R.string.due_today) else str(R.string.due_today_at, DateUtils.formatDateTime(context, k.due, DateUtils.FORMAT_SHOW_TIME))
        }
        val base = Intent(context, ReminderReceiver::class.java)
            .putExtra(ReminderReceiver.EXTRA_KEY, k.key)
            .putExtra(ReminderReceiver.EXTRA_ITEM, k.taskId)
            .putExtra(ReminderReceiver.EXTRA_ACCOUNT, k.accountId)
        val open = PendingIntent.getActivity(
            context, id, Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val later = action(context, base, ReminderReceiver.ACTION_KEPT_LATER, k.key, id)
        val builder = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(k.title)
            .setContentText(text)
            .setCategory(NotificationCompat.CATEGORY_REMINDER)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setShowWhen(false)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(open)
            .setDeleteIntent(later)
            .addAction(0, str(R.string.snooze, AGAIN_MINUTES), later)
            .addAction(0, str(R.string.done), action(context, base, ReminderReceiver.ACTION_DONE, k.key, id))
        try {
            manager.notify(id, builder.build())
        } catch (_: SecurityException) {
            // The permission was taken back between the check and now: nothing to show.
        }
    }

    fun cancel(context: Context, key: String) = NotificationManagerCompat.from(context).cancel(id(key))

    private fun action(context: Context, from: Intent, action: String, key: String, id: Int): PendingIntent =
        PendingIntent.getBroadcast(
            context, id, Intent(from).setAction(action).setData("twentyfourseven://kept/$key/$action".toUri()),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
}
