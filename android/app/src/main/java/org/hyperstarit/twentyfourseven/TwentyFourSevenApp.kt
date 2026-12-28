package org.hyperstarit.twentyfourseven

import android.app.Application
import android.content.Context
import android.os.LocaleList
import androidx.hilt.work.HiltWorkerFactory
import androidx.work.Configuration
import dagger.hilt.android.HiltAndroidApp
import javax.inject.Inject
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import org.hyperstarit.twentyfourseven.sync.SyncScheduler
import org.hyperstarit.twentyfourseven.widget.MonthWidget

@HiltAndroidApp
class TwentyFourSevenApp : Application(), Configuration.Provider {
    @Inject lateinit var workerFactory: HiltWorkerFactory
    @Inject lateinit var scheduler: SyncScheduler
    @Inject lateinit var scope: CoroutineScope
    @Inject lateinit var reminders: org.hyperstarit.twentyfourseven.reminders.ReminderScheduler

    override val workManagerConfiguration: Configuration
        get() = Configuration.Builder().setWorkerFactory(workerFactory).build()

    private var languages = LocaleList.getEmptyLocaleList()

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base)
        Texts.resources = { resources } // before anything else runs, content providers included
    }

    override fun onCreate() {
        super.onCreate()
        languages = resources.configuration.locales
        org.hyperstarit.twentyfourseven.reminders.ReminderReceiver.createChannel(this)
        scope.launch {
            reminders.reschedule()
            scheduler.schedulePeriodic()
            scheduler.requestNow()
        }
    }

    /** Another language: what Android shows for the app outside its screens gets the new words too. */
    override fun onConfigurationChanged(newConfig: android.content.res.Configuration) {
        super.onConfigurationChanged(newConfig)
        if (newConfig.locales == languages) return
        languages = newConfig.locales
        org.hyperstarit.twentyfourseven.reminders.ReminderReceiver.createChannel(this)
        scope.launch { MonthWidget.refresh(this@TwentyFourSevenApp) }
    }
}
