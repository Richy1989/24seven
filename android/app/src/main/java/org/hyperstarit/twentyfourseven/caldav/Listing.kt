package org.hyperstarit.twentyfourseven.caldav

import java.io.IOException
import okhttp3.HttpUrl
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.str

/** What a collection holds or changed: [full] = [listed] is everything (what isn't listed is gone). */
internal class Listing(val full: Boolean, val listed: Map<HttpUrl, String?>, val deleted: List<HttpUrl>, val token: String?)

/**
 * A collection's changes since [stored] (RFC 6578 sync-collection, following truncated answers),
 * or every ETag when the server has no sync tokens ([tokens] false). Calendars and address books alike.
 */
internal suspend fun DavClient.changes(collection: HttpUrl, tokens: Boolean, stored: String?): Listing {
    if (!tokens) return Listing(true, etags(collection), emptyList(), null)
    var since = stored
    var full = since == null
    val listed = LinkedHashMap<HttpUrl, String?>()
    val deleted = ArrayList<HttpUrl>()
    var token: String?
    var rounds = 0
    while (true) {
        val ms = try {
            syncCollection(collection, since)
        } catch (_: DavInvalidSyncTokenException) {
            if (since == null) throw IOException(str(R.string.list_refused))
            since = null
            full = true
            listed.clear()
            deleted.clear()
            continue
        }
        var truncated = false
        for (r in ms.responses) {
            if (r.url == collection || r.url.encodedPath == collection.encodedPath) {
                if (r.status == 507) truncated = true
                continue
            }
            if (r.status == 404 || r.status == 410) deleted += r.url
            else listed[r.url] = r.props.child(DavClient.DAV, "getetag")?.text
        }
        token = ms.syncToken
        // A truncated answer continues from its token; one that doesn't move on is all there is.
        if (!truncated || token == null || token == since || ++rounds >= 100) break
        since = token
    }
    return Listing(full, listed, deleted, token)
}
