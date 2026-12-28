package org.hyperstarit.twentyfourseven.caldav

import java.io.IOException
import kotlinx.coroutines.runBlocking
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** Finding the calendars from no more than the server's name, with the app's client (which follows no redirect itself). */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class DavDiscoveryTest {
    private val fake = FakeCalDav()
    private val http = OkHttpClient.Builder().followRedirects(false).build()

    @After
    fun tearDown() = fake.server.close()

    private fun client() = DavClient(http, fake.url().host, "me", "pw")

    @Test
    fun followsTheWellKnownRedirect() = runBlocking {
        fake.wellKnownRedirect = "/dav/"

        val found = client().discover(fake.url())

        assertEquals("/cal/me/", found.home.encodedPath)
        assertEquals("/principals/me/", found.principal?.encodedPath)
        assertEquals("/card/me/", client().discoverAddressBooks(fake.url(), null)?.encodedPath)
    }

    @Test
    fun followsNoRedirectToAnotherHost() {
        val other = FakeCalDav()
        try {
            val elsewhere = other.url().newBuilder().host(if (fake.url().host == "localhost") "127.0.0.1" else "localhost").build()
            fake.wellKnownRedirect = elsewhere.resolve("/dav/").toString()

            val e = assertThrows(IOException::class.java) { runBlocking { client().discover(fake.url()) } }

            assertTrue(e.message.orEmpty(), elsewhere.host in e.message.orEmpty())
            assertEquals(0, other.requests.size)
        } finally {
            other.server.close()
        }
    }

    @Test
    fun neverGoesFromHttpsToHttp() {
        val from = "https://cloud.example:8443/.well-known/caldav".toHttpUrl()
        fun target(to: String) = DavClient.redirectTarget(from, to.toHttpUrl())?.toString()

        assertEquals("https://cloud.example:8443/remote.php/dav/", target("http://cloud.example/remote.php/dav/"))
        assertEquals("https://cloud.example/remote.php/dav/", target("https://cloud.example/remote.php/dav/"))
        assertEquals(null, target("https://evil.example/remote.php/dav/"))
    }

    @Test
    fun givesUpOnARedirectLoop() {
        fake.wellKnownRedirect = "/.well-known/caldav"

        assertThrows(IOException::class.java) { runBlocking { client().discover(fake.url()) } }
        assertTrue(fake.requests.size < 20)
    }
}
