package org.hyperstarit.twentyfourseven.ui.settings

import android.content.Intent
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import androidx.hilt.lifecycle.viewmodel.compose.hiltViewModel
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import org.hyperstarit.twentyfourseven.BuildConfig
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.accounts.Accounts
import org.hyperstarit.twentyfourseven.briefing.BriefingNotification
import org.hyperstarit.twentyfourseven.push.PushRegistrar
import org.hyperstarit.twentyfourseven.reminders.ReminderPrefs
import org.hyperstarit.twentyfourseven.reminders.ReminderScheduler
import org.hyperstarit.twentyfourseven.str
import org.hyperstarit.twentyfourseven.system.SystemCalendar
import org.hyperstarit.twentyfourseven.system.SystemContacts
import org.hyperstarit.twentyfourseven.ui.calendar.rememberFormats
import org.hyperstarit.twentyfourseven.ui.editor.ChoiceChip
import org.hyperstarit.twentyfourseven.ui.editor.PickTime
import org.hyperstarit.twentyfourseven.ui.theme.AppearancePrefs
import org.hyperstarit.twentyfourseven.ui.theme.Brand
import org.hyperstarit.twentyfourseven.ui.theme.BrandMark
import org.hyperstarit.twentyfourseven.ui.theme.BrandSwitch
import org.hyperstarit.twentyfourseven.ui.theme.Glyphs
import org.hyperstarit.twentyfourseven.ui.theme.Hairline
import org.hyperstarit.twentyfourseven.ui.theme.Palette
import org.hyperstarit.twentyfourseven.ui.theme.Panel
import org.hyperstarit.twentyfourseven.ui.theme.SectionLabel
import org.hyperstarit.twentyfourseven.ui.theme.SettingRow
import org.hyperstarit.twentyfourseven.ui.theme.ThemeChoice
import org.hyperstarit.twentyfourseven.ui.theme.TopBar

@HiltViewModel
class SettingsViewModel @Inject constructor(
    private val appScope: CoroutineScope,
    private val appearance: AppearancePrefs,
    private val reminderPrefs: ReminderPrefs,
    private val reminders: ReminderScheduler,
    private val system: SystemCalendar,
    private val contacts: SystemContacts,
    private val scheduler: org.hyperstarit.twentyfourseven.sync.SyncScheduler,
    private val push: PushRegistrar,
    private val accounts: Accounts,
) : ViewModel() {
    val theme = appearance.theme

    fun setTheme(choice: ThemeChoice) = appearance.setTheme(choice)

    /** Outlives the screen, which Android restarts in the new language. */
    fun tellLanguage(language: String) {
        appScope.launch { accounts.tellLanguage(language) }
    }

    /** The UnifiedPush distributor in use (package name), or null: then the app syncs on a schedule. */
    var pushDistributor by mutableStateOf(push.current())
        private set

    fun refreshPush() {
        pushDistributor = push.current()
    }

    var remindersOn by mutableStateOf(reminderPrefs.enabled)
        private set
    var inSystemCalendar by mutableStateOf(system.enabled && system.permitted())
        private set

    /** On: after the calendar permission was granted. Off: the system calendar loses 24seven's calendars. */
    fun showInSystemCalendar(on: Boolean) {
        inSystemCalendar = on
        appScope.launch {
            if (on) {
                system.enabled = true
                system.sync()
            } else {
                system.turnOff()
            }
        }
    }

    var inSystemContacts by mutableStateOf(contacts.active())
        private set

    /** On: after the contacts permission was granted — everything is pulled again, contacts with it.
     *  Off: 24seven's contacts leave the phone. */
    fun showInSystemContacts(on: Boolean) {
        inSystemContacts = on
        appScope.launch {
            if (on) {
                contacts.turnOn()
                scheduler.requestNow()
            } else {
                contacts.turnOff()
            }
        }
    }

    var briefingOn by mutableStateOf(reminderPrefs.briefingOn)
        private set
    var briefingTime by mutableStateOf(reminderPrefs.briefingTime)
        private set

    fun turnBriefing(on: Boolean) {
        reminderPrefs.briefingOn = on
        briefingOn = on
        appScope.launch { reminders.reschedule() }
    }

    /** A new time: today's briefing may come (again) at it, if that is still ahead. */
    fun changeBriefingTime(time: java.time.LocalTime) {
        reminderPrefs.briefingTime = time
        if (time > java.time.LocalTime.now()) reminderPrefs.briefingShown = null
        briefingTime = time
        appScope.launch { reminders.reschedule() }
    }

    fun turnReminders(on: Boolean) {
        reminderPrefs.enabled = on
        remindersOn = on
        appScope.launch { reminders.reschedule() }
    }
}

/** Everything about this device's 24seven: look, reminders, the phone's calendar, push, accounts. */
@Composable
fun SettingsScreen(
    bottomBar: @Composable () -> Unit,
    attention: Boolean,
    onAccounts: () -> Unit,
    onWidgets: () -> Unit,
    onInstantUpdates: () -> Unit,
    onImport: (android.net.Uri) -> Unit,
    viewModel: SettingsViewModel = hiltViewModel(),
) {
    val context = LocalContext.current
    val c = Brand.colors
    val theme by viewModel.theme.collectAsStateWithLifecycle()
    var notificationsAllowed by remember { mutableStateOf(androidx.core.app.NotificationManagerCompat.from(context).areNotificationsEnabled()) }
    var fullScreenAllowed by remember { mutableStateOf(BriefingNotification.canShowFullScreen(context)) }
    var pickingBriefingTime by remember { mutableStateOf(false) }
    val formats = rememberFormats()
    // Coming back from the system's notification settings.
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        notificationsAllowed = androidx.core.app.NotificationManagerCompat.from(context).areNotificationsEnabled()
        fullScreenAllowed = BriefingNotification.canShowFullScreen(context)
        viewModel.refreshPush()
    }
    val pickIcs = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri -> uri?.let(onImport) }
    val askCalendar = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted ->
        if (granted.values.all { it }) viewModel.showInSystemCalendar(true)
    }
    val askContacts = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted ->
        if (granted.values.all { it }) viewModel.showInSystemContacts(true)
    }

    Scaffold(containerColor = Color.Transparent, bottomBar = bottomBar, topBar = { TopBar(str(R.string.settings)) }) { padding ->
        Column(
            Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState()).padding(horizontal = 16.dp).padding(bottom = 24.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            SectionLabel(str(R.string.accounts), Modifier.padding(start = 4.dp, top = 8.dp))
            Panel(padding = 0.dp, border = if (attention) c.danger.copy(alpha = 0.4f) else c.hairline) {
                SettingRow(
                    Glyphs.user, str(R.string.accounts),
                    subtitle = if (attention) str(R.string.accounts_attention) else str(R.string.accounts_hint),
                    subtitleColor = if (attention) c.dangerInk else c.textDim,
                    onClick = onAccounts,
                    trailing = { Icon(Glyphs.chevronRight, null, tint = c.textFaint, modifier = Modifier.size(20.dp)) },
                )
            }

            SectionLabel(str(R.string.appearance), Modifier.padding(start = 4.dp, top = 14.dp))
            Panel {
                Text(str(R.string.theme), style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = c.text)
                Text(str(R.string.theme_hint), style = MaterialTheme.typography.bodySmall, color = c.textDim)
                Spacer(Modifier.height(12.dp))
                val systemDark = androidx.compose.foundation.isSystemInDarkTheme()
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    ThemeChoice.entries.chunked(3).forEach { row ->
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            row.forEach { choice ->
                                ThemeSwatch(choice, choice.palette(systemDark), selected = theme == choice, Modifier.weight(1f)) { viewModel.setTheme(choice) }
                            }
                            repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
                        }
                    }
                }
            }

            LanguagePanel(viewModel::tellLanguage)

            SectionLabel(str(R.string.reminders), Modifier.padding(start = 4.dp, top = 14.dp))
            Panel(padding = 0.dp) {
                SettingRow(
                    Glyphs.bell, str(R.string.reminders_here),
                    subtitle = if (viewModel.remindersOn && !notificationsAllowed) str(R.string.notifications_off)
                    else str(R.string.reminders_here_hint),
                    subtitleColor = if (viewModel.remindersOn && !notificationsAllowed) c.dangerInk else c.textDim,
                    onClick = if (viewModel.remindersOn && !notificationsAllowed) {
                        {
                            context.startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName))
                        }
                    } else null,
                    trailing = { BrandSwitch(viewModel.remindersOn, viewModel::turnReminders) },
                )
                Hairline(Modifier.padding(start = 66.dp))
                val briefingBlocked = viewModel.briefingOn && (!notificationsAllowed || !fullScreenAllowed)
                SettingRow(
                    Glyphs.calendar, str(R.string.briefing),
                    subtitle = when {
                        !viewModel.briefingOn -> str(R.string.briefing_off_hint)
                        !notificationsAllowed -> str(R.string.notifications_off)
                        !fullScreenAllowed -> str(R.string.briefing_plain)
                        else -> str(R.string.briefing_on_hint, formats.timeOf(viewModel.briefingTime))
                    },
                    subtitleColor = if (briefingBlocked) c.dangerInk else c.textDim,
                    onClick = when {
                        !viewModel.briefingOn -> null
                        !notificationsAllowed -> {
                            { context.startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)) }
                        }
                        !fullScreenAllowed -> {
                            { context.startActivity(Intent(Settings.ACTION_MANAGE_APP_USE_FULL_SCREEN_INTENT, "package:${context.packageName}".toUri())) }
                        }
                        else -> {
                            { pickingBriefingTime = true }
                        }
                    },
                    trailing = { BrandSwitch(viewModel.briefingOn, viewModel::turnBriefing) },
                )
            }
            if (pickingBriefingTime) {
                PickTime(viewModel.briefingTime, formats.is24h, { pickingBriefingTime = false }) { viewModel.changeBriefingTime(it) }
            }

            SectionLabel(str(R.string.this_phone), Modifier.padding(start = 4.dp, top = 14.dp))
            Panel(padding = 0.dp) {
                SettingRow(
                    Glyphs.phone, str(R.string.phone_calendar),
                    subtitle = str(R.string.phone_calendar_hint),
                    trailing = {
                        BrandSwitch(viewModel.inSystemCalendar, { on ->
                            if (on) askCalendar.launch(arrayOf(android.Manifest.permission.READ_CALENDAR, android.Manifest.permission.WRITE_CALENDAR))
                            else viewModel.showInSystemCalendar(false)
                        })
                    },
                )
                Hairline(Modifier.padding(start = 66.dp))
                SettingRow(
                    Glyphs.users, str(R.string.phone_contacts),
                    subtitle = str(R.string.phone_contacts_hint),
                    trailing = {
                        BrandSwitch(viewModel.inSystemContacts, { on ->
                            if (on) askContacts.launch(arrayOf(android.Manifest.permission.READ_CONTACTS, android.Manifest.permission.WRITE_CONTACTS))
                            else viewModel.showInSystemContacts(false)
                        })
                    },
                )
                Hairline(Modifier.padding(start = 66.dp))
                SettingRow(
                    Glyphs.zap, str(R.string.instant_updates),
                    subtitle = viewModel.pushDistributor?.let { str(R.string.instant_on_hint, appLabel(context, it)) }
                        ?: str(R.string.instant_off_hint),
                    onClick = onInstantUpdates,
                    trailing = {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            if (viewModel.pushDistributor != null) StatusPill(str(R.string.on))
                            Icon(Glyphs.chevronRight, null, tint = c.textFaint, modifier = Modifier.size(20.dp))
                        }
                    },
                )
                Hairline(Modifier.padding(start = 66.dp))
                SettingRow(
                    Glyphs.folder, str(R.string.import_file),
                    subtitle = str(R.string.import_file_hint),
                    onClick = { pickIcs.launch(arrayOf("text/calendar", "text/x-vcalendar", "application/ics", "application/octet-stream")) },
                    trailing = { Icon(Glyphs.chevronRight, null, tint = c.textFaint, modifier = Modifier.size(20.dp)) },
                )
                Hairline(Modifier.padding(start = 66.dp))
                SettingRow(
                    Glyphs.widget, str(R.string.widgets),
                    subtitle = str(R.string.widgets_hint),
                    onClick = onWidgets,
                    trailing = { Icon(Glyphs.chevronRight, null, tint = c.textFaint, modifier = Modifier.size(20.dp)) },
                )
            }

            Column(Modifier.fillMaxWidth().padding(top = 28.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                BrandMark(36.dp)
                Spacer(Modifier.height(8.dp))
                Text("24seven", style = MaterialTheme.typography.titleLarge, color = c.text)
                SectionLabel(str(R.string.version, BuildConfig.VERSION_NAME), Modifier.padding(top = 2.dp))
            }
        }
    }
}

/** A miniature of a theme: its canvas, a surface card, and the spectrum. */
/** The app's language; hidden while there is nothing to choose between. */
@Composable
private fun LanguagePanel(onPicked: (String) -> Unit) {
    val c = Brand.colors
    val context = LocalContext.current
    val offered = remember(context) { AppLanguage.offered(context) }
    if (offered.size < 2) return
    val picked = remember(context) { AppLanguage.picked(context, offered) }
    Panel(Modifier.padding(top = 10.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Glyphs.globe, null, tint = c.textDim, modifier = Modifier.size(20.dp))
            Text(str(R.string.language), style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = c.text, modifier = Modifier.weight(1f).padding(horizontal = 14.dp))
            ChoiceChip(
                picked?.let(AppLanguage::nameOf) ?: str(R.string.language_phone),
                listOf<Pair<java.util.Locale?, String>>(null to str(R.string.language_phone)) + offered.map { it to AppLanguage.nameOf(it) },
                { onPicked(AppLanguage.pick(context, it)) }, // Android restarts the activity in it
            )
        }
    }
}

@Composable
private fun ThemeSwatch(choice: ThemeChoice, palette: Palette, selected: Boolean, modifier: Modifier, onClick: () -> Unit) {
    val c = Brand.colors
    Column(
        modifier.clip(RoundedCornerShape(14.dp)).clickable(role = Role.RadioButton, onClick = onClick),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            Modifier.fillMaxWidth().height(64.dp).clip(RoundedCornerShape(12.dp))
                .background(palette.bg)
                .border(if (selected) 2.dp else 1.dp, if (selected) c.accent else c.hairline, RoundedCornerShape(12.dp))
                .padding(8.dp),
        ) {
            if (choice == ThemeChoice.AUTO) {
                // Half Daylight, half Midnight.
                Box(Modifier.fillMaxSize().clip(RoundedCornerShape(6.dp)).background(Palette.Daylight.bg))
                Box(Modifier.fillMaxSize().padding(start = 24.dp).clip(RoundedCornerShape(6.dp)).background(Palette.Midnight.surface))
            } else {
                Column(Modifier.fillMaxSize().clip(RoundedCornerShape(6.dp)).background(palette.surface).padding(6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Box(Modifier.fillMaxWidth(0.8f).height(5.dp).clip(RoundedCornerShape(3.dp)).background(palette.grad))
                    Box(Modifier.fillMaxWidth(0.55f).height(4.dp).clip(RoundedCornerShape(2.dp)).background(palette.hairlineStrong))
                    Box(Modifier.fillMaxWidth(0.7f).height(4.dp).clip(RoundedCornerShape(2.dp)).background(palette.hairline))
                }
            }
        }
        Text(
            choice.label, style = MaterialTheme.typography.labelMedium, color = if (selected) c.text else c.textDim,
            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal, modifier = Modifier.padding(top = 6.dp, bottom = 2.dp), maxLines = 1,
        )
    }
}

@Composable
private fun StatusPill(text: String) {
    val c = Brand.colors
    Text(
        text, style = Brand.label, color = c.highlight,
        modifier = Modifier.clip(RoundedCornerShape(99.dp)).background(c.highlight.copy(alpha = 0.12f))
            .border(1.dp, c.highlight.copy(alpha = 0.35f), RoundedCornerShape(99.dp)).padding(horizontal = 10.dp, vertical = 4.dp),
    )
}

/** An installed app's name, for "through ntfy". */
internal fun appLabel(context: android.content.Context, packageName: String): String = runCatching {
    val pm = context.packageManager
    pm.getApplicationLabel(pm.getApplicationInfo(packageName, 0)).toString()
}.getOrDefault(packageName)
