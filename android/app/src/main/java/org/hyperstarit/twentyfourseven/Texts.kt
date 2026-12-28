package org.hyperstarit.twentyfourseven

import android.content.res.Resources
import androidx.annotation.PluralsRes
import androidx.annotation.StringRes

/** Where [str] gets its texts from: the app's resources, which follow the language picked for the app. */
object Texts {
    lateinit var resources: () -> Resources

    /** The language [str] speaks ("de-AT"): servers are asked to answer in it. */
    fun language(): String = resources().configuration.locales[0].toLanguageTag()
}

/**
 * A text in the app's language, from `res/values*`/strings.xml. Works anywhere, not only in the UI:
 * errors and notifications are worded where they come up. Changing the language recreates the
 * activity, so screens needn't watch for it; never keep a text in a constant.
 */
fun str(@StringRes id: Int, vararg args: Any?): String =
    if (args.isEmpty()) Texts.resources().getString(id) else Texts.resources().getString(id, *args)

/** A text that depends on a count; the count is also its first argument unless others are given. */
fun plural(@PluralsRes id: Int, count: Int, vararg args: Any?): String =
    if (args.isEmpty()) Texts.resources().getQuantityString(id, count, count) else Texts.resources().getQuantityString(id, count, *args)
