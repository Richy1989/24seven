package org.hyperstarit.twentyfourseven.sync

import java.io.IOException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.accounts.Accounts
import org.hyperstarit.twentyfourseven.auth.SessionEndedException
import org.hyperstarit.twentyfourseven.data.db.AccountKind
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.net.isCertificateChange
import org.hyperstarit.twentyfourseven.net.isCertificateRefusal
import org.hyperstarit.twentyfourseven.str

/**
 * Syncs every account, one sync at a time. An account that needs the user — signed out by its
 * server, or a certificate that changed — is left alone until they have acted: asking again
 * couldn't help, and a server counting failures could lock the account.
 */
class SyncRunner(
    private val db: AppDatabase,
    private val accounts: Accounts,
    private val calendarIt: CalendarItSync,
    private val calDav: org.hyperstarit.twentyfourseven.caldav.CalDavSync? = null,
    /** What changed may move reminders: they are set again after every sync. */
    private val afterSync: suspend () -> Unit = {},
) {
    private val mutex = Mutex()

    /** True when every account that could sync did; false when one should be tried again later. */
    suspend fun syncAll(): Boolean = mutex.withLock {
        var allDone = true
        for (account in db.accounts().all()) {
            if (account.needsSignIn || account.certificateChanged) continue
            try {
                when (account.kind) {
                    AccountKind.CALENDARIT -> {
                        calendarIt.sync(account)
                        // Not needed for syncing; one that fails is tried again at the next sync.
                        runCatching { accounts.registerDeviceIfNeeded(account) }
                    }
                    AccountKind.CALDAV -> calDav?.sync(account) ?: continue
                    else -> continue
                }
            } catch (_: SessionEndedException) {
                // Accounts marked it as needing sign-in.
            } catch (_: org.hyperstarit.twentyfourseven.caldav.DavAuthException) {
                // Asking again with the same password could only walk the account into the server's lockout.
                accounts.markSignedOut(account.id, str(R.string.password_refused))
            } catch (e: ProtocolException) {
                db.accounts().setError(account.id, e.message)
            } catch (e: IOException) {
                when {
                    e.isCertificateChange() ->
                        db.accounts().setCertificateChanged(account.id, str(R.string.certificate_changed_check))
                    e.isCertificateRefusal() -> {
                        db.accounts().setError(account.id, str(R.string.certificate_untrusted))
                        allDone = false
                    }
                    else -> {
                        db.accounts().setError(account.id, e.message?.takeIf { it.isNotBlank() } ?: str(R.string.no_server))
                        allDone = false
                    }
                }
            }
        }
        runCatching { afterSync() }
        allDone
    }
}
