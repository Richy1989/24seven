package org.hyperstarit.twentyfourseven.ui.home

import android.text.format.DateUtils
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.input.TextFieldState
import androidx.compose.foundation.text.input.clearText
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedSecureTextField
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
import androidx.compose.ui.unit.dp
import androidx.core.graphics.toColorInt
import androidx.hilt.lifecycle.viewmodel.compose.hiltViewModel
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewModelScope
import dagger.hilt.android.lifecycle.HiltViewModel
import java.io.IOException
import javax.inject.Inject
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.accounts.Accounts
import org.hyperstarit.twentyfourseven.accounts.UntrustedCertificateException
import org.hyperstarit.twentyfourseven.data.db.AccountEntity
import org.hyperstarit.twentyfourseven.data.db.AccountKind
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.CalendarEntity
import org.hyperstarit.twentyfourseven.data.db.NoticeEntity
import org.hyperstarit.twentyfourseven.data.db.scopedKey
import org.hyperstarit.twentyfourseven.net.CertificateInfo
import org.hyperstarit.twentyfourseven.net.UnauthorizedException
import org.hyperstarit.twentyfourseven.plural
import org.hyperstarit.twentyfourseven.str
import org.hyperstarit.twentyfourseven.sync.LocalChanges
import org.hyperstarit.twentyfourseven.sync.PendingChanges
import org.hyperstarit.twentyfourseven.sync.SyncRunner
import org.hyperstarit.twentyfourseven.ui.accounts.CertificateDialog
import org.hyperstarit.twentyfourseven.ui.theme.Banner
import org.hyperstarit.twentyfourseven.ui.theme.Brand
import org.hyperstarit.twentyfourseven.ui.theme.ColorDot
import org.hyperstarit.twentyfourseven.ui.theme.GhostButton
import org.hyperstarit.twentyfourseven.ui.theme.Glyphs
import org.hyperstarit.twentyfourseven.ui.theme.Hairline
import org.hyperstarit.twentyfourseven.ui.theme.IconTile
import org.hyperstarit.twentyfourseven.ui.theme.Panel
import org.hyperstarit.twentyfourseven.ui.theme.PrimaryButton
import org.hyperstarit.twentyfourseven.ui.theme.RoundIconButton
import org.hyperstarit.twentyfourseven.ui.theme.SectionLabel
import org.hyperstarit.twentyfourseven.ui.theme.SettingRow
import org.hyperstarit.twentyfourseven.ui.theme.TextAction
import org.hyperstarit.twentyfourseven.ui.theme.TopBar
import org.hyperstarit.twentyfourseven.ui.theme.fieldColors

data class AccountSection(val account: AccountEntity, val calendars: List<Pair<CalendarEntity, Int>>)

data class HomeState(val sections: List<AccountSection> = emptyList(), val notices: List<NoticeEntity> = emptyList(),
    /** Changes waiting to be sent, per account. */
    val pending: Map<String, Int> = emptyMap(),
    val stuck: List<StuckChange> = emptyList(),
)

/** A change that has failed several times: which, and why. The rest is sent regardless. */
data class StuckChange(val accountId: String, val kind: String, val entityId: String, val title: String, val reason: String?)

@HiltViewModel
class HomeViewModel @Inject constructor(
    db: AppDatabase,
    private val accounts: Accounts,
    private val runner: SyncRunner,
    private val changes: LocalChanges,
    private val push: org.hyperstarit.twentyfourseven.push.PushRegistrar,
) : ViewModel() {
    val state = combine(
        accounts.all, db.calendars().observeAll(), db.events().observeCounts(), db.notices().observeAll(), db.outbox().observeAll(),
    ) { all, calendars, counts, notices, queue ->
        val byCalendar = counts.associate { scopedKey(it.accountId, it.calendarId) to it.count }
        HomeState(
            sections = all.map { a -> AccountSection(a, calendars.filter { it.accountId == a.id }.map { it to (byCalendar[scopedKey(it.accountId, it.id)] ?: 0) }) },
            notices = notices,
            pending = queue.groupingBy { it.accountId }.eachCount(),
            stuck = queue.filter { it.attempts >= PendingChanges.TELL_AFTER }.distinctBy { it.accountId to it.entityId }
                .map { StuckChange(it.accountId, it.entityKind, it.entityId, changes.titleOf(it.accountId, it.entityKind, it.entityId), it.lastError) },
        )
    }.stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), HomeState())

    var syncing by mutableStateOf(false)
        private set
    var message by mutableStateOf<String?>(null)
    var certificateReview by mutableStateOf<Pair<String, CertificateInfo>?>(null)
        private set

    fun syncNow() {
        if (syncing) return
        syncing = true
        viewModelScope.launch {
            try { runner.syncAll() } finally { syncing = false }
        }
    }

    fun signInAgain(account: AccountEntity, password: String, done: (String?) -> Unit) {
        viewModelScope.launch {
            val error = try {
                accounts.signInAgain(account.id, password)
                syncNow()
                null
            } catch (e: UnauthorizedException) {
                e.errors.firstOrNull() ?: str(R.string.wrong_password)
            } catch (e: UntrustedCertificateException) {
                certificateReview = account.id to e.certificate
                str(R.string.certificate_changed)
            } catch (e: IOException) {
                e.message ?: str(R.string.no_server)
            }
            done(error)
        }
    }

    /** Mails a reset link for an account that has to sign in again; [done] gets what to tell the user. */
    fun forgotPassword(account: AccountEntity, done: (String) -> Unit) {
        viewModelScope.launch {
            done(
                try {
                    accounts.requestPasswordReset(account.server.toHttpUrl(), account.username, account.certificatePin)
                    org.hyperstarit.twentyfourseven.ui.accounts.RESET_SENT
                } catch (e: UntrustedCertificateException) {
                    certificateReview = account.id to e.certificate
                    str(R.string.certificate_changed)
                } catch (e: IOException) {
                    e.message ?: str(R.string.no_server)
                },
            )
        }
    }

    fun reviewCertificate(account: AccountEntity) {
        viewModelScope.launch {
            try {
                certificateReview = account.id to (accounts.presentedCertificate(account.id) ?: return@launch)
            } catch (e: IOException) {
                message = str(R.string.no_server_detail, e.message)
            }
        }
    }

    fun trustReviewed() {
        val (accountId, info) = certificateReview ?: return
        certificateReview = null
        viewModelScope.launch {
            accounts.trustCertificate(accountId, info.sha256)
            syncNow()
        }
    }

    fun dismissReview() {
        certificateReview = null
    }

    fun remove(account: AccountEntity) {
        viewModelScope.launch {
            push.forget(account.id)
            accounts.remove(account.id)
        }
    }

    fun reapply(notice: NoticeEntity) {
        viewModelScope.launch { changes.reapply(notice.id) }
    }

    fun discard(change: StuckChange) {
        viewModelScope.launch { changes.discard(change.accountId, change.kind, change.entityId) }
    }

    fun dismiss(notice: NoticeEntity) {
        viewModelScope.launch { changes.dismiss(notice.id) }
    }
}

/** The accounts, their calendars, and what the user should know about their changes. */
@Composable
fun AccountsScreen(onBack: () -> Unit, onAddAccount: () -> Unit, onProfile: (AccountEntity) -> Unit, viewModel: HomeViewModel = hiltViewModel()) {
    androidx.activity.compose.BackHandler(onBack = onBack)
    val c = Brand.colors
    val state by viewModel.state.collectAsStateWithLifecycle()
    var signingIn by remember { mutableStateOf<AccountEntity?>(null) }
    var removing by remember { mutableStateOf<AccountEntity?>(null) }

    Scaffold(
        containerColor = Color.Transparent,
        topBar = {
            Column {
                TopBar(
                    str(R.string.accounts),
                    navigation = { RoundIconButton(Glyphs.back, str(R.string.back), onBack) },
                    actions = { RoundIconButton(Glyphs.sync, str(R.string.sync_now), viewModel::syncNow) },
                )
                if (viewModel.syncing) LinearProgressIndicator(Modifier.fillMaxWidth().height(2.dp), color = c.highlight, trackColor = Color.Transparent)
            }
        },
    ) { padding ->
        LazyColumn(
            modifier = Modifier.fillMaxSize().padding(padding),
            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            val pending = state.pending.values.sum()
            if (pending > 0) {
                item { Banner(plural(R.plurals.changes_waiting, pending), warning = false) }
            }
            items(state.stuck, key = { "s${it.accountId}/${it.entityId}" }) { change ->
                StuckCard(change, onDiscard = { viewModel.discard(change) })
            }
            viewModel.message?.let { item { Banner(it) } }
            items(state.notices, key = { "n${it.id}" }) { notice ->
                NoticeCard(notice, onReapply = { viewModel.reapply(notice) }, onDismiss = { viewModel.dismiss(notice) })
            }
            items(state.sections, key = { "a${it.account.id}" }) { section ->
                AccountCard(
                    section,
                    onSignIn = { signingIn = section.account },
                    onReviewCertificate = { viewModel.reviewCertificate(section.account) },
                    onRemove = { removing = section.account },
                    onProfile = { onProfile(section.account) },
                )
            }
            item {
                GhostButton(str(R.string.add_another_account), onAddAccount, Modifier.fillMaxWidth().padding(top = 6.dp), icon = Glyphs.plus)
            }
        }
    }

    signingIn?.let { account ->
        SignInAgainDialog(account, onDone = { signingIn = null }, viewModel = viewModel)
    }
    removing?.let { account ->
        AlertDialog(
            onDismissRequest = { removing = null },
            icon = { Icon(Glyphs.alert, null, tint = c.dangerInk) },
            title = { Text(str(R.string.remove_account_question)) },
            text = {
                val unsent = state.pending[account.id] ?: 0
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (unsent > 0) {
                        Text(
                            plural(R.plurals.changes_lost, unsent),
                            color = c.dangerInk,
                        )
                    }
                    Text(str(R.string.remove_account_text, account.username), color = c.textDim)
                }
            },
            confirmButton = { TextAction(str(R.string.remove), { viewModel.remove(account); removing = null }, color = c.dangerInk) },
            dismissButton = { TextAction(str(R.string.cancel), { removing = null }, color = c.textDim) },
        )
    }
    viewModel.certificateReview?.let { (_, info) ->
        CertificateDialog(info, changed = true, onTrust = viewModel::trustReviewed, onCancel = viewModel::dismissReview)
    }
}

@Composable
private fun AccountCard(section: AccountSection, onSignIn: () -> Unit, onReviewCertificate: () -> Unit, onRemove: () -> Unit, onProfile: () -> Unit) {
    val c = Brand.colors
    val account = section.account
    var menu by remember { mutableStateOf(false) }
    val status = when {
        account.certificateChanged -> str(R.string.certificate_changed)
        account.needsSignIn -> str(R.string.signed_out_by_server)
        account.lastError != null -> account.lastError
        account.lastSyncAt != null -> str(R.string.synced_when, DateUtils.getRelativeTimeSpanString(account.lastSyncAt))
        else -> str(R.string.not_synced_yet)
    }
    val problem = account.certificateChanged || account.needsSignIn || account.lastError != null
    Panel(padding = 0.dp, border = if (problem) c.danger.copy(alpha = 0.4f) else c.hairline) {
        Row(Modifier.fillMaxWidth().padding(start = 16.dp, top = 14.dp, end = 6.dp, bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            IconTile(Glyphs.server)
            Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                Text(account.username, style = MaterialTheme.typography.titleMedium, color = c.text)
                Text(
                    if (account.certificatePin != null) str(R.string.own_certificate, account.server) else account.server,
                    style = MaterialTheme.typography.bodySmall, color = c.textDim,
                )
            }
            Box {
                RoundIconButton(Glyphs.more, str(R.string.account_options), { menu = true }, filled = false)
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }, containerColor = c.surface2, shape = RoundedCornerShape(14.dp)) {
                    DropdownMenuItem(
                        text = { Text(str(R.string.remove_account), color = c.dangerInk) },
                        leadingIcon = { Icon(Glyphs.trash, null, tint = c.dangerInk, modifier = Modifier.size(18.dp)) },
                        onClick = { menu = false; onRemove() },
                    )
                }
            }
        }
        Row(Modifier.padding(start = 16.dp, end = 16.dp, bottom = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(8.dp).clip(CircleShape).background(if (problem) c.danger else c.highlight))
            Text(status, style = MaterialTheme.typography.bodySmall, color = if (problem) c.dangerInk else c.textDim, modifier = Modifier.padding(start = 8.dp))
        }
        if (account.needsSignIn) PrimaryButton(str(R.string.sign_in_again), onSignIn, Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 12.dp))
        if (account.certificateChanged) GhostButton(str(R.string.review_certificate), onReviewCertificate, Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 12.dp), icon = Glyphs.shield)
        if (account.kind == AccountKind.CALENDARIT && !account.needsSignIn && !account.certificateChanged) {
            Hairline()
            SettingRow(
                Glyphs.user, str(R.string.profile),
                subtitle = str(R.string.profile_hint),
                onClick = onProfile,
                trailing = { Icon(Glyphs.chevronRight, null, tint = c.textFaint, modifier = Modifier.size(20.dp)) },
            )
        }
        if (section.calendars.isNotEmpty()) {
            Hairline()
            SectionLabel(str(R.string.calendars), Modifier.padding(start = 16.dp, top = 12.dp, bottom = 4.dp))
            section.calendars.forEach { (calendar, count) ->
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    ColorDot(calendar.color?.let(::parseColor) ?: c.accent, size = 12.dp)
                    Text(calendar.name, style = MaterialTheme.typography.bodyLarge, color = c.text, modifier = Modifier.weight(1f).padding(horizontal = 12.dp))
                    Text(
                        plural(R.plurals.events_count, count).let { if (calendar.readOnly) str(R.string.read_only_suffix, it) else it },
                        style = MaterialTheme.typography.bodySmall, color = c.textFaint,
                    )
                }
            }
            Spacer(Modifier.height(8.dp))
        }
    }
}

/** A change the server keeps failing: it is tried again, unless the user gives it up. */
@Composable
private fun StuckCard(change: StuckChange, onDiscard: () -> Unit) {
    val c = Brand.colors
    Panel {
        Text(str(R.string.change_not_sent, change.title), style = MaterialTheme.typography.titleSmall, color = c.text)
        Text(
            (change.reason?.trimEnd('.')?.plus(". ") ?: "") + str(R.string.change_retrying),
            style = MaterialTheme.typography.bodySmall, color = c.textDim, modifier = Modifier.padding(top = 6.dp),
        )
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.End) {
            TextAction(str(R.string.discard_change), onDiscard, color = c.dangerInk)
        }
    }
}

@Composable
private fun NoticeCard(notice: NoticeEntity, onReapply: () -> Unit, onDismiss: () -> Unit) {
    val c = Brand.colors
    Panel(border = c.danger.copy(alpha = 0.35f)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Glyphs.alert, null, tint = c.dangerInk, modifier = Modifier.size(18.dp))
            Text(str(R.string.change_not_saved, notice.title), style = MaterialTheme.typography.titleSmall, color = c.text, modifier = Modifier.padding(start = 10.dp))
        }
        Text(notice.message, style = MaterialTheme.typography.bodySmall, color = c.textDim, modifier = Modifier.padding(top = 6.dp))
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.End) {
            if (notice.op != null) TextAction(str(R.string.apply_mine), onReapply)
            TextAction("OK", onDismiss, color = c.textDim)
        }
    }
}

@Composable
private fun SignInAgainDialog(account: AccountEntity, onDone: () -> Unit, viewModel: HomeViewModel) {
    val password = remember { TextFieldState() }
    var error by remember { mutableStateOf<String?>(null) }
    var info by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    AlertDialog(
        onDismissRequest = onDone,
        title = { Text(str(R.string.sign_in_again)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(str(R.string.account_on_server, account.username, account.server), color = Brand.colors.textDim)
                OutlinedSecureTextField(state = password, label = { Text(str(R.string.password)) }, shape = RoundedCornerShape(12.dp), colors = fieldColors())
                error?.let { Text(it, color = Brand.colors.dangerInk) }
                info?.let { Text(it, color = Brand.colors.textDim) }
                if (account.kind == AccountKind.CALENDARIT) {
                    TextAction(str(R.string.forgot_password), enabled = !busy, onClick = {
                        busy = true
                        error = null
                        viewModel.forgotPassword(account) { busy = false; info = it }
                    })
                }
            }
        },
        confirmButton = {
            TextAction(str(R.string.sign_in), enabled = !busy, onClick = {
                busy = true
                viewModel.signInAgain(account, password.text.toString()) { e ->
                    busy = false
                    if (e == null) { password.clearText(); onDone() } else error = e
                }
            })
        },
        dismissButton = { TextAction(str(R.string.cancel), onDone, color = Brand.colors.textDim) },
    )
}

private fun parseColor(hex: String): Color? = runCatching { Color(hex.toColorInt()) }.getOrNull()
