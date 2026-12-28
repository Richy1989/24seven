package org.hyperstarit.twentyfourseven.caldav

import android.util.Log
import androidx.room.withTransaction
import java.io.IOException
import java.util.UUID
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonObject
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.contacts.VCard
import org.hyperstarit.twentyfourseven.data.db.AccountEntity
import org.hyperstarit.twentyfourseven.data.db.AddressBookEntity
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.ContactData
import org.hyperstarit.twentyfourseven.data.db.ContactEntity
import org.hyperstarit.twentyfourseven.data.db.DavAccountEntity
import org.hyperstarit.twentyfourseven.data.db.DavAddressBookEntity
import org.hyperstarit.twentyfourseven.data.db.DavCardEntity
import org.hyperstarit.twentyfourseven.data.db.OutboxEntity
import org.hyperstarit.twentyfourseven.str
import org.hyperstarit.twentyfourseven.sync.Ops

/**
 * The contacts of a CalDAV account, from the same server's CardDAV address books (RFC 6352) —
 * into the same contacts store a 24seven account fills, so the phone's contacts mirror works alike.
 *
 * A contact is its vCard as the server sent it; edits were already made over that text, so a
 * push sends it whole: PUT with If-Match on the version the user edited (412 = changed elsewhere,
 * the server's copy wins), or DELETE. Pull per address book: sync-collection or ETags, then
 * addressbook-multiget, as for calendars.
 */
internal class CardDavSync(private val db: AppDatabase) {
    private val json = Json { ignoreUnknownKeys = true }

    // ---------------------------------------------------------------- push

    /** Sends the queued changes to one contact. Throws what [DavClient] throws; the caller decides. */
    suspend fun push(account: AccountEntity, client: DavClient, id: String, ops: List<OutboxEntity>) {
        val a = account.id
        val res = db.dav().card(a, id)
        val base = ops.first().baseVersion
        val edit = db.contacts().edit(a, id)
        val contact = when {
            edit == null -> {
                // A change applied again from a notice: its last whole edit, on the server's copy now.
                val server = db.contacts().server(a, id)?.data ?: return
                val data = ops.lastOrNull { it.op == Ops.CONTACT_UPDATE }?.data?.let { json.parseToJsonElement(it).jsonObject } ?: return
                server.copy(
                    vcard = (data["vCard"] as? JsonPrimitive)?.contentOrNull ?: return,
                    addressBookId = (data["addressBookId"] as? JsonPrimitive)?.contentOrNull ?: server.addressBookId,
                )
            }
            edit.localDeleted -> {
                if (res != null) client.delete(res.href.toHttpUrl(), base ?: res.etag)
                forget(a, id)
                return
            }
            else -> edit.data
        }
        val book = db.dav().addressBooks(a).firstOrNull { it.addressBookId == contact.addressBookId }
            ?: throw DavHttpException(404, str(R.string.address_book_gone))
        val doc = VCard.parse(contact.vcard) ?: throw DavHttpException(422, str(R.string.contact_unreadable))
        // CardDAV wants a UID in every card; one the app made always has one.
        val vcard = if (doc.uid != null) contact.vcard else VCard.write(doc.apply { set("UID", contact.id) })
        val uid = doc.uid ?: contact.id

        val href: HttpUrl
        val etag: String?
        if (res != null && res.addressBookId == book.addressBookId) {
            href = res.href.toHttpUrl()
            etag = client.put(href, vcard, ifMatch = base ?: res.etag, create = false, type = DavClient.VCARD)
        } else {
            href = book.href.toHttpUrl().resolve(resourceName(uid)) ?: throw IOException(str(R.string.bad_address_book_address))
            etag = client.put(href, vcard, ifMatch = null, create = true, type = DavClient.VCARD)
            // Moved to another address book: the old copy goes.
            if (res != null) runCatching { client.delete(res.href.toHttpUrl(), base ?: res.etag) }
        }
        db.withTransaction {
            // Without an ETag the next pull reads it again (the server may have changed what was sent).
            db.contacts().upsert(listOf(ContactEntity(contact.copy(vcard = vcard, version = etag))))
            db.dav().putCard(DavCardEntity(a, id, book.addressBookId, href.toString(), etag))
        }
    }

    private fun resourceName(uid: String) =
        (if (uid.matches(Regex("[A-Za-z0-9._@-]{1,200}"))) uid else UUID.randomUUID().toString()) + ".vcf"

    private suspend fun forget(accountId: String, id: String) = db.withTransaction {
        db.contacts().deleteServer(accountId, listOf(id))
        db.dav().deleteCard(accountId, id)
    }

    // ---------------------------------------------------------------- pull

    suspend fun pull(account: AccountEntity, client: DavClient, dav: DavAccountEntity) {
        val a = account.id
        val home = try {
            home(account, client, dav)
        } catch (e: DavAuthException) {
            throw e
        } catch (e: IOException) {
            // Not known yet whether there are address books: asked again next time. The calendars are synced.
            Log.w(TAG, "Couldn't look for address books", e)
            return
        }
        val infos = home?.let { client.addressBooks(it) }.orEmpty()
        val stored = db.dav().addressBooks(a).associateBy { it.addressBookId }
        val rows = infos.sortedBy { it.name.orEmpty().lowercase() }.mapIndexed { i, b ->
            AddressBookEntity(
                id = b.url.encodedPath, accountId = a, name = b.name ?: b.url.pathSegments.lastOrNull { it.isNotEmpty() } ?: str(R.string.contacts),
                color = null, sortOrder = i, version = b.ctag.orEmpty(),
            )
        }
        val ids = rows.map { it.id }
        db.withTransaction {
            db.contacts().upsertBooks(rows)
            db.contacts().deleteOtherBooks(a, ids)
            db.dav().putAddressBooks(infos.map { b -> b.url.encodedPath.let { DavAddressBookEntity(a, it, b.url.toString(), stored[it]?.syncToken, stored[it]?.ctag) } })
            db.dav().deleteOtherAddressBooks(a, ids)
            db.dav().deleteCardsOutside(a, ids)
            db.contacts().orphans(a).chunked(CHUNK).forEach { db.contacts().deleteServer(a, it) }
        }
        for (info in infos) pullBook(a, client, info, stored[info.url.encodedPath])
    }

    /** The address book home: found once (also when the account was added before CardDAV was looked for). */
    private suspend fun home(account: AccountEntity, client: DavClient, dav: DavAccountEntity): HttpUrl? {
        dav.addressBookHomeUrl?.let { return if (it.isEmpty()) null else it.toHttpUrl() }
        val found = client.discoverAddressBooks(account.server.toHttpUrl(), dav.principalUrl?.toHttpUrl())
        db.dav().setAddressBookHome(account.id, found?.toString().orEmpty())
        return found
    }

    private suspend fun pullBook(a: String, client: DavClient, info: DavAddressBookInfo, stored: DavAddressBookEntity?) {
        val bookId = info.url.encodedPath
        val unchanged = stored != null && ((info.ctag != null && info.ctag == stored.ctag) || (info.syncToken != null && info.syncToken == stored.syncToken))
        if (unchanged) return

        val listing = client.changes(info.url, info.syncToken != null, stored?.syncToken)
        val known = db.dav().cardsIn(a, bookId).associateBy { it.href }
        db.withTransaction {
            val gone = listing.deleted.mapNotNull { known[it.toString()] } +
                if (listing.full) known.values.filter { it.href.toHttpUrl() !in listing.listed } else emptyList()
            gone.forEach { forget(a, it.contactId) }
        }
        val fetch = listing.listed.filter { (url, etag) -> known[url.toString()]?.let { it.etag == null || it.etag != etag } ?: true }.keys.toList()
        for (chunk in fetch.chunked(MULTIGET)) {
            val got = client.cardMultiget(info.url, chunk)
            db.withTransaction {
                for ((r, data) in got) {
                    val href = r.url.toString()
                    val before = known[href] ?: db.dav().cardByHref(a, href)
                    if (r.status == 404 || r.status == 410) {
                        before?.let { forget(a, it.contactId) }
                        continue
                    }
                    if (data == null || VCard.parse(data) == null) continue
                    val etag = r.props.child(DavClient.DAV, "getetag")?.text
                    val id = before?.contactId ?: UUID.randomUUID().toString()
                    db.contacts().upsert(listOf(ContactEntity(ContactData(id, a, bookId, data, etag))))
                    db.dav().putCard(DavCardEntity(a, id, bookId, href, etag))
                }
            }
        }
        db.dav().setAddressBookSynced(a, bookId, listing.token, info.ctag)
    }

    companion object {
        private const val TAG = "CardDavSync"
        private const val CHUNK = 500
        private const val MULTIGET = 50
    }
}
