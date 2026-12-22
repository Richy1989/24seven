package org.hyperstarit.twentyfourseven.system

import android.Manifest
import android.accounts.Account
import android.content.ContentProviderOperation
import android.content.ContentResolver
import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.content.pm.PackageManager
import android.database.Cursor
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.ContactsContract
import android.provider.ContactsContract.CommonDataKinds.GroupMembership
import android.provider.ContactsContract.CommonDataKinds.Photo
import android.provider.ContactsContract.Data
import android.provider.ContactsContract.Groups
import android.provider.ContactsContract.RawContacts
import android.util.Log
import androidx.core.content.ContextCompat
import androidx.core.content.edit
import androidx.room.withTransaction
import java.io.ByteArrayOutputStream
import java.security.MessageDigest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.hyperstarit.twentyfourseven.contacts.ContactCard
import org.hyperstarit.twentyfourseven.contacts.ContactFields
import org.hyperstarit.twentyfourseven.contacts.DataRow
import org.hyperstarit.twentyfourseven.contacts.ProviderContacts
import org.hyperstarit.twentyfourseven.contacts.VCard
import org.hyperstarit.twentyfourseven.data.db.AccountEntity
import org.hyperstarit.twentyfourseven.data.db.AccountKind
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.ContactData
import org.hyperstarit.twentyfourseven.sync.LocalChanges

/**
 * Shows the accounts' contacts (24seven, or a CalDAV account's CardDAV address books) in the phone's own contacts store, where the Contacts app, the dialer
 * and messengers see and edit them. Each 24seven account is the Android account the system
 * calendar uses too ([SystemAccounts]); each address book is a group of it; each contact a raw
 * contact written as its sync adapter.
 *
 * The phone's 24seven data stays the truth, as for the calendar: a run first takes in what other
 * apps changed (written over the contact's vCard — only the fields that changed — and queued for
 * the server like any edit), then writes 24seven's state over the store. A raw contact keeps:
 * SOURCE_ID = the contact's id, SYNC1 = its address book, SYNC2 = a fingerprint of what was written
 * (an unchanged contact isn't written again), SYNC3 = the picture as the store keeps it (a picture
 * changed in another app is taken in; one that wasn't is never replaced by the store's smaller copy).
 */
class SystemContacts(
    private val context: Context,
    private val db: AppDatabase,
    private val changes: LocalChanges,
    private val systemAccounts: SystemAccounts,
) {
    private val mutex = Mutex()
    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val resolver: ContentResolver = context.contentResolver

    var enabled: Boolean
        get() = prefs.getBoolean("enabled", false)
        private set(value) = prefs.edit { putBoolean("enabled", value) }

    fun permitted(): Boolean = listOf(Manifest.permission.READ_CONTACTS, Manifest.permission.WRITE_CONTACTS)
        .all { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED }

    /** On and allowed: only then are contacts synced to the phone at all. */
    fun active(): Boolean = enabled && permitted()

    /** Turned on: the next pull of every 24seven account lists everything, contacts included
     *  (CalDAV accounts read their address books whole: nothing of them was kept while off), and one without any is asked again. */
    suspend fun turnOn() {
        enabled = true
        db.accounts().resetCursors(AccountKind.CALENDARIT)
        db.dav().forgetMissingAddressBookHomes()
    }

    /** Turned off: 24seven's contacts leave the phone — the store's copy and the app's own. */
    suspend fun turnOff() = mutex.withLock {
        enabled = false
        withContext(Dispatchers.IO) {
            db.withTransaction { db.accounts().all().forEach { db.contacts().forget(it.id) } }
            systemAccounts.stop(ContactsContract.AUTHORITY) { android ->
                resolver.delete(RawContacts.CONTENT_URI.asSyncAdapter(android), null, null)
                resolver.delete(Groups.CONTENT_URI.asSyncAdapter(android), null, null)
            }
        }
    }

    /** Brings the store in step; does nothing while it's off or not permitted. */
    suspend fun sync() = mutex.withLock {
        withContext(Dispatchers.IO) {
            if (!active()) return@withContext
            try {
                for ((account, android) in systemAccounts.ensure(ContactsContract.AUTHORITY)) {
                    if (db.contacts().books(account.id).isEmpty()) continue // nothing pulled yet (or a server without address books)
                    showUngrouped(android)
                    val groups = syncGroups(account, android)
                    val taken = importChanges(account, android, groups)
                    export(account, android, groups, taken)
                }
            } catch (e: Exception) {
                // A store that misbehaves must not take 24seven's sync down with it.
                Log.w(TAG, "System contacts sync failed", e)
            }
        }
    }

    // ------------------------------------------------------------------ groups (address books)

    /** Contacts outside every group are shown too (new ones from the Contacts app are). */
    private fun showUngrouped(android: Account) {
        val uri = ContactsContract.Settings.CONTENT_URI.asSyncAdapter(android)
        val values = ContentValues().apply {
            put(ContactsContract.Settings.ACCOUNT_NAME, android.name)
            put(ContactsContract.Settings.ACCOUNT_TYPE, android.type)
            put(ContactsContract.Settings.UNGROUPED_VISIBLE, 1)
            put(ContactsContract.Settings.SHOULD_SYNC, 1)
        }
        val selection = "${ContactsContract.Settings.ACCOUNT_NAME} = ? AND ${ContactsContract.Settings.ACCOUNT_TYPE} = ?"
        val args = arrayOf(android.name, android.type)
        // Written only when it differs: every write tells the Contacts app, which asks for a sync — a loop.
        val current = resolver.query(uri, arrayOf(ContactsContract.Settings.UNGROUPED_VISIBLE, ContactsContract.Settings.SHOULD_SYNC), selection, args, null)
            ?.use { c -> if (c.moveToFirst()) c.getInt(0) to c.getInt(1) else null }
        when (current) {
            null -> resolver.insert(uri, values)
            1 to 1 -> Unit
            else -> resolver.update(uri, values, selection, args)
        }
    }

    /** One group per address book: book id → group row id. */
    private suspend fun syncGroups(account: AccountEntity, android: Account): Map<String, Long> {
        val uri = Groups.CONTENT_URI.asSyncAdapter(android)
        val books = db.contacts().books(account.id)
        val existing = groups(android)
        val titles = groupTitles(android)
        for (b in books) {
            val values = ContentValues().apply {
                put(Groups.ACCOUNT_NAME, android.name)
                put(Groups.ACCOUNT_TYPE, android.type)
                put(Groups.SOURCE_ID, b.id)
                put(Groups.TITLE, b.name)
                put(Groups.GROUP_VISIBLE, 1)
                put(Groups.SHOULD_SYNC, 1)
            }
            val id = existing[b.id]
            // Unchanged groups aren't written: a write wakes the Contacts app, which asks for a sync again.
            if (id == null) resolver.insert(uri, values) else if (titles[id] != b.name) resolver.update(withId(uri, id), values, null, null)
        }
        existing.filterKeys { id -> books.none { it.id == id } }.values.forEach { resolver.delete(withId(uri, it), null, null) }
        return groups(android)
    }

    /** Group row id → title, for groups as this sync left them (visible, synced). */
    private fun groupTitles(android: Account): Map<Long, String?> = buildMap {
        resolver.query(
            Groups.CONTENT_URI.asSyncAdapter(android), arrayOf(Groups._ID, Groups.TITLE),
            "${Groups.ACCOUNT_NAME} = ? AND ${Groups.ACCOUNT_TYPE} = ? AND ${Groups.DELETED} = 0 AND " +
                "${Groups.GROUP_VISIBLE} = 1 AND ${Groups.SHOULD_SYNC} = 1",
            arrayOf(android.name, android.type), null,
        )?.use { c -> while (c.moveToNext()) put(c.getLong(0), c.getString(1)) }
    }

    private fun groups(android: Account): Map<String, Long> = buildMap {
        resolver.query(
            Groups.CONTENT_URI.asSyncAdapter(android), arrayOf(Groups._ID, Groups.SOURCE_ID),
            "${Groups.ACCOUNT_NAME} = ? AND ${Groups.ACCOUNT_TYPE} = ? AND ${Groups.DELETED} = 0", arrayOf(android.name, android.type), null,
        )?.use { c -> while (c.moveToNext()) c.getString(1)?.let { put(it, c.getLong(0)) } }
    }

    // ------------------------------------------------------------------ in: what other apps changed

    private suspend fun importChanges(account: AccountEntity, android: Account, groups: Map<String, Long>): Map<Long, Long?> {
        val taken = HashMap<Long, Long?>()
        val rawUri = RawContacts.CONTENT_URI.asSyncAdapter(android)
        val books = db.contacts().books(account.id).map { it.id }
        val firstBook = books.firstOrNull() ?: return taken
        val bookOfGroup = groups.entries.associate { (book, group) -> group to book }
        val rows = query(
            rawUri, arrayOf(RawContacts._ID, RawContacts.SOURCE_ID, RawContacts.DELETED, RawContacts.SYNC1, RawContacts.SYNC3, RawContacts.VERSION),
            "${RawContacts.ACCOUNT_NAME} = ? AND ${RawContacts.ACCOUNT_TYPE} = ? AND " +
                "(${RawContacts.DIRTY} = 1 OR ${RawContacts.DELETED} = 1 OR ${RawContacts.SOURCE_ID} IS NULL)",
            arrayOf(android.name, android.type),
        )
        for (row in rows) {
            val rawId = (row[RawContacts._ID] as Number).toLong()
            val sourceId = row[RawContacts.SOURCE_ID] as? String
            taken[rawId] = (row[RawContacts.VERSION] as? Number)?.toLong()
            try {
                if ((row[RawContacts.DELETED] as? Number)?.toInt() == 1) {
                    if (sourceId != null) changes.deleteContact(account.id, sourceId)
                    resolver.delete(withId(rawUri, rawId), null, null)
                    continue
                }
                val data = dataRows(rawId)
                val book = data.firstOrNull { it.mimeType == GroupMembership.CONTENT_ITEM_TYPE }
                    ?.let { (it.values[GroupMembership.GROUP_ROW_ID] as? Number)?.toLong() }?.let(bookOfGroup::get)
                    ?: (row[RawContacts.SYNC1] as? String)?.takeIf { it in books }
                    ?: firstBook
                val photoRow = data.firstOrNull { it.mimeType == Photo.CONTENT_ITEM_TYPE }
                if (sourceId == null) {
                    val fields = ProviderContacts.fields(data, ContactFields())
                    if (fields.fullName == null && ContactCard.deriveName(fields) == null) continue // an empty contact: nothing to keep yet
                    val card = ContactCard.newCard(java.util.UUID.randomUUID().toString())
                    ContactCard.apply(card, fields)
                    if (photoRow != null) ContactCard.setPhoto(card, picture(rawId, photoRow))
                    val id = changes.createContact(ContactData("", account.id, book, VCard.write(card), null))
                    resolver.update(withId(rawUri, rawId), ContentValues().apply {
                        put(RawContacts.SOURCE_ID, id)
                        put(RawContacts.SYNC1, book)
                    }, null, null)
                    continue
                }
                val current = db.contacts().live(account.id, sourceId)?.data
                if (current == null) {
                    // Gone from 24seven meanwhile: the store's copy goes too.
                    resolver.delete(withId(rawUri, rawId), null, null)
                    continue
                }
                val card = VCard.parse(current.vcard) ?: continue
                val before = VCard.write(card)
                ContactCard.apply(card, ProviderContacts.fields(data, ContactCard.read(card)))
                when {
                    photoRow == null -> if (ContactCard.photo(card) != null) ContactCard.setPhoto(card, null)
                    photoMark(photoRow) != row[RawContacts.SYNC3] -> picture(rawId, photoRow)?.let { ContactCard.setPhoto(card, it) }
                }
                val after = VCard.write(card)
                if (after != before || book != current.addressBookId) {
                    changes.updateContact(current.copy(vcard = after, addressBookId = book))
                }
            } catch (e: Exception) {
                Log.w(TAG, "Couldn't take in a change from the contacts store", e)
            }
        }
        return taken
    }

    /** The picture the store holds for a raw contact: the full one, made small enough for a vCard. */
    private fun picture(rawId: Long, photoRow: DataRow): ByteArray? {
        val full = runCatching {
            val uri = Uri.withAppendedPath(ContentUris.withAppendedId(RawContacts.CONTENT_URI, rawId), RawContacts.DisplayPhoto.CONTENT_DIRECTORY)
            resolver.openAssetFileDescriptor(uri, "r")?.use { it.createInputStream().readBytes() }
        }.getOrNull() ?: (photoRow.values[Photo.PHOTO] as? ByteArray)
        return full?.let(::small)
    }

    /** At most [MAX_PICTURE] bytes: larger pictures are scaled down and sent as JPEG. */
    private fun small(bytes: ByteArray): ByteArray? {
        if (bytes.size <= MAX_PICTURE && ContactCard.imageType(bytes) != null) return bytes
        val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return null
        var side = 720
        while (side >= 180) {
            val scale = minOf(1f, side.toFloat() / maxOf(bitmap.width, bitmap.height))
            val scaled = Bitmap.createScaledBitmap(bitmap, (bitmap.width * scale).toInt().coerceAtLeast(1), (bitmap.height * scale).toInt().coerceAtLeast(1), true)
            val out = ByteArrayOutputStream()
            scaled.compress(Bitmap.CompressFormat.JPEG, 85, out)
            if (out.size() <= MAX_PICTURE) return out.toByteArray()
            side /= 2
        }
        return null
    }

    /** What identifies the store's copy of a picture: its file, else its thumbnail's hash. */
    private fun photoMark(photoRow: DataRow): String? =
        (photoRow.values[Photo.PHOTO_FILE_ID] as? Number)?.let { "f$it" }
            ?: (photoRow.values[Photo.PHOTO] as? ByteArray)?.let { "b" + hash(it) }

    // ------------------------------------------------------------------ out: 24seven's state

    /** [taken]: the rows whose changes were just read, with the version they had. */
    private suspend fun export(account: AccountEntity, android: Account, groups: Map<String, Long>, taken: Map<Long, Long?>) {
        val rawUri = RawContacts.CONTENT_URI.asSyncAdapter(android)
        val dataUri = Data.CONTENT_URI.asSyncAdapter(android)
        val contacts = db.contacts().liveFor(account.id).map { it.data }
        val present = query(
            rawUri, arrayOf(RawContacts._ID, RawContacts.SOURCE_ID, RawContacts.SYNC2, RawContacts.DIRTY, RawContacts.VERSION),
            "${RawContacts.ACCOUNT_NAME} = ? AND ${RawContacts.ACCOUNT_TYPE} = ? AND ${RawContacts.DELETED} = 0",
            arrayOf(android.name, android.type),
        ).mapNotNull { r -> (r[RawContacts.SOURCE_ID] as? String)?.let { it to r } }.toMap()

        val ops = ArrayList<ContentProviderOperation>()
        fun flush() {
            if (ops.isEmpty()) return
            resolver.applyBatch(ContactsContract.AUTHORITY, ArrayList(ops))
            ops.clear()
        }
        val withPicture = mutableListOf<String>()
        val people = HashSet<String>()
        for (c in contacts) {
            val card = VCard.parse(c.vcard) ?: continue
            if (ContactCard.isGroup(card)) continue // a group card ("Family") is nobody to call
            people += c.id
            val group = groups[c.addressBookId]
            val fingerprint = hash("${c.vcard}\u0000${c.addressBookId}\u0000$group".toByteArray())
            val row = present[c.id]
            val dirty = (row?.get(RawContacts.DIRTY) as? Number)?.toInt() == 1
            if (row != null && row[RawContacts.SYNC2] == fingerprint && !dirty) continue
            // Changed by another app since it was read above: left for the next sync to take in.
            if (row != null && dirty && taken[(row[RawContacts._ID] as Number).toLong()] != (row[RawContacts.VERSION] as? Number)?.toLong()) continue
            val photo = ContactCard.photo(card)
            val rows = ProviderContacts.rows(ContactCard.read(card), photo) +
                listOfNotNull(group?.let { DataRow(GroupMembership.CONTENT_ITEM_TYPE, mapOf(GroupMembership.GROUP_ROW_ID to it)) })
            // A picture can be large: it goes alone, so no batch comes near Binder's limit.
            if (photo != null) flush()
            val start = ops.size
            if (row == null) {
                ops += ContentProviderOperation.newInsert(rawUri).withValues(ContentValues().apply {
                    put(RawContacts.ACCOUNT_NAME, android.name)
                    put(RawContacts.ACCOUNT_TYPE, android.type)
                    put(RawContacts.SOURCE_ID, c.id)
                    put(RawContacts.SYNC1, c.addressBookId)
                    put(RawContacts.SYNC2, fingerprint)
                }).build()
                for (r in rows) ops += ContentProviderOperation.newInsert(dataUri).withValues(values(r)).withValueBackReference(Data.RAW_CONTACT_ID, start).build()
            } else {
                val rawId = (row[RawContacts._ID] as Number).toLong()
                ops += ContentProviderOperation.newUpdate(withId(rawUri, rawId)).withValues(ContentValues().apply {
                    put(RawContacts.SYNC1, c.addressBookId)
                    put(RawContacts.SYNC2, fingerprint)
                    put(RawContacts.DIRTY, 0)
                }).build()
                ops += ContentProviderOperation.newDelete(dataUri).withSelection("${Data.RAW_CONTACT_ID} = ?", arrayOf(rawId.toString())).build()
                for (r in rows) ops += ContentProviderOperation.newInsert(dataUri).withValues(values(r).apply { put(Data.RAW_CONTACT_ID, rawId) }).build()
            }
            if (photo != null) {
                flush()
                withPicture += c.id
            } else if (ops.size >= BATCH) {
                flush()
            }
        }
        // A card that can't be read keeps the row it has.
        val wanted = contacts.filter { it.id in people || VCard.parse(it.vcard) == null }.map { it.id }.toSet()
        for ((id, row) in present) if (id !in wanted) ops += ContentProviderOperation.newDelete(withId(rawUri, (row[RawContacts._ID] as Number).toLong())).build()
        flush()
        if (withPicture.isNotEmpty()) rememberPictures(android, withPicture)
    }

    /** Notes how the store keeps each picture just written (see [photoMark]). */
    private fun rememberPictures(android: Account, contactIds: List<String>) {
        val rawUri = RawContacts.CONTENT_URI.asSyncAdapter(android)
        for (chunk in contactIds.chunked(200)) {
            val raws = query(
                rawUri, arrayOf(RawContacts._ID),
                "${RawContacts.ACCOUNT_NAME} = ? AND ${RawContacts.ACCOUNT_TYPE} = ? AND ${RawContacts.SOURCE_ID} IN (${chunk.joinToString(",") { "?" }})",
                arrayOf(android.name, android.type, *chunk.toTypedArray()),
            ).map { (it[RawContacts._ID] as Number).toLong() }
            for (rawId in raws) {
                val mark = dataRows(rawId).firstOrNull { it.mimeType == Photo.CONTENT_ITEM_TYPE }?.let(::photoMark) ?: continue
                resolver.update(withId(rawUri, rawId), ContentValues().apply { put(RawContacts.SYNC3, mark) }, null, null)
            }
        }
    }

    private fun values(r: DataRow) = ContentValues().apply {
        put(Data.MIMETYPE, r.mimeType)
        for ((k, v) in r.values) when (v) {
            null -> putNull(k)
            is Int -> put(k, v)
            is Long -> put(k, v)
            is ByteArray -> put(k, v)
            else -> put(k, v.toString())
        }
    }

    // ------------------------------------------------------------------ store plumbing

    private fun dataRows(rawId: Long): List<DataRow> =
        query(Data.CONTENT_URI, DATA_COLUMNS, "${Data.RAW_CONTACT_ID} = ?", arrayOf(rawId.toString()))
            .mapNotNull { r -> (r[Data.MIMETYPE] as? String)?.let { DataRow(it, r - Data.MIMETYPE) } }

    private fun query(uri: Uri, columns: Array<String>, selection: String, args: Array<String>): List<Map<String, Any?>> =
        resolver.query(uri, columns, selection, args, null)?.use { c -> generateSequence { if (c.moveToNext()) read(c) else null }.toList() }.orEmpty()

    private fun read(c: Cursor): Map<String, Any?> = (0 until c.columnCount).associate { i ->
        c.getColumnName(i) to when (c.getType(i)) {
            Cursor.FIELD_TYPE_INTEGER -> c.getLong(i)
            Cursor.FIELD_TYPE_FLOAT -> c.getDouble(i)
            Cursor.FIELD_TYPE_STRING -> c.getString(i)
            Cursor.FIELD_TYPE_BLOB -> c.getBlob(i)
            else -> null
        }
    }

    private fun Uri.asSyncAdapter(account: Account): Uri = buildUpon()
        .appendQueryParameter(ContactsContract.CALLER_IS_SYNCADAPTER, "true")
        .appendQueryParameter(RawContacts.ACCOUNT_NAME, account.name)
        .appendQueryParameter(RawContacts.ACCOUNT_TYPE, account.type)
        .build()

    private fun withId(base: Uri, id: Long): Uri = ContentUris.withAppendedId(base, id).buildUpon().encodedQuery(base.encodedQuery).build()

    private fun hash(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }.take(32)

    companion object {
        private const val TAG = "SystemContacts"
        const val PREFS = "system_contacts"
        private const val BATCH = 300

        /** A picture sent to the server: well inside its 512 KB per card, base64 included. */
        private const val MAX_PICTURE = 300 * 1024

        private val DATA_COLUMNS = arrayOf(
            Data.MIMETYPE, Data.IS_PRIMARY,
            Data.DATA1, Data.DATA2, Data.DATA3, Data.DATA4, Data.DATA5, Data.DATA6, Data.DATA7, Data.DATA8, Data.DATA9,
            Data.DATA10, Data.DATA11, Data.DATA12, Data.DATA13, Data.DATA14, Data.DATA15,
        )
    }
}
