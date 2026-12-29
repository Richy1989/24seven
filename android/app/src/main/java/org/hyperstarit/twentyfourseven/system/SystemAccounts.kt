package org.hyperstarit.twentyfourseven.system

import android.accounts.Account
import android.accounts.AccountManager
import android.content.ContentResolver
import android.content.Context
import android.os.Bundle
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.data.db.AccountEntity
import org.hyperstarit.twentyfourseven.data.db.AppDatabase

/**
 * The Android accounts behind the system calendar and the system contacts: one per 24seven
 * account, of 24seven's own type, shared by both. They exist while either is on; turning one off
 * only stops its part, so the other keeps its data.
 */
class SystemAccounts(private val context: Context, private val db: AppDatabase) {
    private val manager = AccountManager.get(context)
    private val mutex = Mutex()
    val accountType: String = context.getString(R.string.account_type)

    /** Whether the calendar or the contacts mirror is on (their own switches). */
    fun inUse(): Boolean = listOf(SystemCalendar.PREFS, SystemContacts.PREFS)
        .any { context.getSharedPreferences(it, Context.MODE_PRIVATE).getBoolean("enabled", false) }

    /** Every 24seven account with its Android account (made where missing), syncing [authority]. */
    suspend fun ensure(authority: String): List<Pair<AccountEntity, Account>> = mutex.withLock {
        val ours = db.accounts().all()
        val existing = manager.getAccountsByType(accountType).associateBy { manager.getUserData(it, KEY_ID) }
        // A 24seven account that went takes its Android account along — with its calendars and contacts.
        existing.filterKeys { id -> ours.none { it.id == id } }.values.forEach { manager.removeAccountExplicitly(it) }
        ours.map { a ->
            val android = existing[a.id] ?: Account(nameOf(a), accountType).also {
                manager.addAccountExplicitly(it, null, Bundle().apply { putString(KEY_ID, a.id) })
            }
            // Every run, not only at creation: an account made by a run that failed half-way gets them too.
            if (ContentResolver.getIsSyncable(android, authority) != 1) ContentResolver.setIsSyncable(android, authority, 1)
            if (!ContentResolver.getSyncAutomatically(android, authority)) ContentResolver.setSyncAutomatically(android, authority, true)
            a to android
        }
    }

    /** The 24seven account behind the Android account called [name]. */
    fun idOf(name: String?): String? = manager.getAccountsByType(accountType).firstOrNull { it.name == name }?.let { manager.getUserData(it, KEY_ID) }

    /**
     * [authority]'s part is turned off: with nothing else on, the accounts go (and Android removes
     * what they held); else [clear] empties each account's part and it stops syncing it.
     */
    suspend fun stop(authority: String, clear: (Account) -> Unit) = mutex.withLock {
        val accounts = manager.getAccountsByType(accountType)
        if (!inUse()) {
            accounts.forEach { manager.removeAccountExplicitly(it) }
            return@withLock
        }
        for (a in accounts) {
            runCatching { clear(a) }
            ContentResolver.setIsSyncable(a, authority, 0)
        }
    }

    /** "me@example.com (cal.example.com)": unique, and what the user sees in other apps. */
    private fun nameOf(a: AccountEntity) = "${a.username} (${a.server.toHttpUrlOrNull()?.host ?: a.server})"

    companion object {
        const val KEY_ID = "twentyfourseven_account_id"
    }
}
