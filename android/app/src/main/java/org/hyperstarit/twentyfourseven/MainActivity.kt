package org.hyperstarit.twentyfourseven

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.LifecycleOwner
import dagger.hilt.android.AndroidEntryPoint
import javax.inject.Inject
import kotlinx.coroutines.launch
import org.hyperstarit.twentyfourseven.sync.SyncScheduler
import org.hyperstarit.twentyfourseven.ui.AppRoot
import org.hyperstarit.twentyfourseven.ui.RootViewModel
import org.hyperstarit.twentyfourseven.ui.theme.AppTheme

@AndroidEntryPoint
class MainActivity : ComponentActivity() {
    companion object {
        const val EXTRA_DATE = "org.hyperstarit.twentyfourseven.DATE"
    }

    @Inject lateinit var scheduler: SyncScheduler
    @Inject lateinit var push: org.hyperstarit.twentyfourseven.push.PushRegistrar
    @Inject lateinit var scope: kotlinx.coroutines.CoroutineScope
    @Inject lateinit var appearance: org.hyperstarit.twentyfourseven.ui.theme.AppearancePrefs
    private val root: RootViewModel by viewModels()

    override fun onNewIntent(intent: android.content.Intent) {
        super.onNewIntent(intent)
        take(intent)
    }

    private fun take(intent: android.content.Intent?) {
        intent ?: return
        val request = org.hyperstarit.twentyfourseven.system.CalendarIntents.read(intent, java.time.ZoneId.systemDefault())
        if (request != null) {
            root.ask(request)
        } else {
            openFrom(intent)
            importFrom(intent)
        }
    }

    /** A calendar file opened with or shared to the app: the import sheet shows what it holds. */
    private fun importFrom(intent: android.content.Intent?) {
        intent ?: return
        val source = when (intent.action) {
            android.content.Intent.ACTION_VIEW -> intent.data?.let(::fileSource)
            android.content.Intent.ACTION_SEND -> {
                val stream = androidx.core.content.IntentCompat.getParcelableExtra(intent, android.content.Intent.EXTRA_STREAM, android.net.Uri::class.java)
                stream?.let(::fileSource) ?: intent.getStringExtra(android.content.Intent.EXTRA_TEXT)
                    ?.takeIf { it.contains("BEGIN:VCALENDAR", ignoreCase = true) }
                    ?.let { org.hyperstarit.twentyfourseven.ui.importing.ImportSource.Text(it) }
            }
            else -> null
        } ?: return
        root.pendingImport = source
    }

    /** Only what another app hands over (content://): never a file path, which could name this app's own files. */
    private fun fileSource(uri: android.net.Uri) =
        uri.takeIf { it.scheme == android.content.ContentResolver.SCHEME_CONTENT && !org.hyperstarit.twentyfourseven.system.CalendarIntents.isCalendar(it) }?.let { org.hyperstarit.twentyfourseven.ui.importing.ImportSource.File(it) }

    /** A day tapped in the widget opens that day. */
    private fun openFrom(intent: android.content.Intent?) {
        intent?.getStringExtra(EXTRA_DATE)?.let { runCatching { java.time.LocalDate.parse(it) }.getOrNull() }?.let { root.openDate.value = it }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        // The splash stays until the accounts are read, so the wrong screen never flashes.
        installSplashScreen().setKeepOnScreenCondition { root.hasAccounts.value == null }
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        // Coming back to the app is a good moment to catch up.
        lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onStart(owner: LifecycleOwner) = scheduler.requestNow()
        })
        // Instant updates when a UnifiedPush distributor is set (or the only one installed); this
        // also renews the endpoints at every start. Not when the user turned them off.
        if (!push.turnedOff) {
            org.unifiedpush.android.connector.UnifiedPush.tryUseCurrentOrDefaultDistributor(this) { ok ->
                if (ok) scope.launch { push.registerAll() }
            }
        }
        // Not again when the activity is recreated (rotation): the day was opened, the sheet is up or was dismissed.
        if (savedInstanceState == null) {
            take(intent)
        }
        setContent {
            val choice by appearance.theme.collectAsState()
            val palette = choice.palette(isSystemInDarkTheme())
            // The status and navigation bar icons follow the app's theme, not the phone's.
            LaunchedEffect(palette.isDark) {
                val transparent = android.graphics.Color.TRANSPARENT
                val style = if (palette.isDark) SystemBarStyle.dark(transparent) else SystemBarStyle.light(transparent, transparent)
                enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
            }
            AppTheme(palette) { AppRoot(root) }
        }
    }
}
