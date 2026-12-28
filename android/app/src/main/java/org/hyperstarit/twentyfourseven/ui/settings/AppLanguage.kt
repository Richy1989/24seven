package org.hyperstarit.twentyfourseven.ui.settings

import android.app.LocaleConfig
import android.app.LocaleManager
import android.content.Context
import android.os.LocaleList
import java.util.Locale

/**
 * The app's own language, kept by Android (the same choice as in the system's app settings).
 * Which ones there are comes from the `values-*` folders, so a new translation needs no code.
 */
object AppLanguage {
    fun offered(context: Context): List<Locale> {
        val locales = LocaleConfig(context).supportedLocales ?: return emptyList()
        return List(locales.size()) { locales[it] }.sortedBy { nameOf(it) }
    }

    /** The picked one of [offered], or null while the app follows the phone. */
    fun picked(context: Context, offered: List<Locale>): Locale? {
        val picked = manager(context).applicationLocales.takeUnless { it.isEmpty }?.get(0) ?: return null
        return offered.firstOrNull { it.toLanguageTag() == picked.toLanguageTag() } ?: offered.firstOrNull { it.language == picked.language }
    }

    /** Returns the tag of the language the app is in from now on. */
    fun pick(context: Context, locale: Locale?): String {
        val manager = manager(context)
        manager.applicationLocales = when (locale) {
            null -> LocaleList.getEmptyLocaleList()
            else -> LocaleList(inRegion(locale, manager.systemLocales[0]?.country.orEmpty()))
        }
        return (locale ?: manager.systemLocales[0] ?: Locale.ENGLISH).toLanguageTag()
    }

    /** [locale] in the phone's region: it decides the first day of the week, and picking English in Austria mustn't move that. */
    fun inRegion(locale: Locale, region: String): Locale =
        if (locale.country.isNotEmpty() || region.isEmpty()) locale else Locale.Builder().setLocale(locale).setRegion(region).build()

    /** Its name in the language itself. */
    fun nameOf(locale: Locale): String = locale.getDisplayName(locale).replaceFirstChar { it.titlecase(locale) }

    private fun manager(context: Context) = context.getSystemService(LocaleManager::class.java)
}
