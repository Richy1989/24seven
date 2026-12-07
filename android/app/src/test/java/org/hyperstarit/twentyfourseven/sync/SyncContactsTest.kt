package org.hyperstarit.twentyfourseven.sync

import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import java.time.Clock
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import org.hyperstarit.twentyfourseven.accounts.Accounts
import org.hyperstarit.twentyfourseven.accounts.DeviceInfo
import org.hyperstarit.twentyfourseven.auth.SecretStore
import org.hyperstarit.twentyfourseven.auth.Tokens
import org.hyperstarit.twentyfourseven.contacts.ContactCard
import org.hyperstarit.twentyfourseven.contacts.VCard
import org.hyperstarit.twentyfourseven.data.db.AccountEntity
import org.hyperstarit.twentyfourseven.data.db.AppDatabase
import org.hyperstarit.twentyfourseven.data.db.ContactData
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** Contacts in a 24seven account's sync: asked for only when on, stored as vCards, edits sent whole. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class SyncContactsTest {
    private class MemorySecrets : SecretStore {
        val tokens = mutableMapOf<String, Tokens>()
        override suspend fun tokens(accountId: String) = tokens[accountId]
        override suspend fun saveTokens(accountId: String, tokens: Tokens?) {
            if (tokens == null) this.tokens.remove(accountId) else this.tokens[accountId] = tokens
        }
        override suspend fun deviceId() = "device-1"
    }

    private val fake = FakeServer()
    private lateinit var db: AppDatabase
    private lateinit var changes: LocalChanges
    private lateinit var runner: SyncRunner
    private lateinit var account: AccountEntity
    private var contactsOn = true

    @Before
    fun setUp() = runBlocking {
        db = Room.inMemoryDatabaseBuilder(ApplicationProvider.getApplicationContext(), AppDatabase::class.java).allowMainThreadQueries().build()
        val device = object : DeviceInfo {
            override val name = "Test"
            override val appVersion = "0"
        }
        val accounts = Accounts(db, MemorySecrets(), OkHttpClient(), Json { ignoreUnknownKeys = true }, Clock.systemUTC(), device)
        changes = LocalChanges(db, Clock.systemUTC()) {}
        runner = SyncRunner(db, accounts, CalendarItSync(db, accounts, Clock.systemUTC(), changes, contactsOn = { contactsOn }))
        account = accounts.addCalendarIt(fake.url(), "me@test", "pw", pin = null)
    }

    @After
    fun tearDown() {
        db.close()
        fake.server.close()
    }

    private suspend fun names() = db.contacts().liveFor(account.id).map { ContactCard.read(VCard.parse(it.data.vcard)!!).fullName.orEmpty() }.sorted()

    @Test
    fun contactsArePulled_OnlyWhileTheyAreOn() = runBlocking {
        contactsOn = false
        fake.pages = mutableListOf(FakeServer.page(cursor = "c1"))
        runner.syncAll()
        assertEquals(listOf(false), fake.pullContacts)
        assertTrue(db.contacts().books(account.id).isEmpty())

        contactsOn = true
        fake.pages = mutableListOf(
            FakeServer.page(
                books = listOf(FakeServer.book()), contacts = listOf(FakeServer.contact("k1", "Ada"), FakeServer.contact("k2", "Bob")),
                contactsReset = true, cursor = "c2",
            ),
        )
        runner.syncAll()
        assertEquals(true, fake.pullContacts.last())
        assertEquals(listOf("Ada", "Bob"), names())
        assertEquals("Contacts", db.contacts().books(account.id).single().name)
    }

    @Test
    fun aCompleteListing_DropsWhatItDidntName_AndDeletionsGo() = runBlocking {
        fake.pages = mutableListOf(
            FakeServer.page(books = listOf(FakeServer.book()), contacts = listOf(FakeServer.contact("k1", "Ada"), FakeServer.contact("k2", "Bob")), contactsReset = true),
        )
        runner.syncAll()

        fake.pages = mutableListOf(FakeServer.page(books = listOf(FakeServer.book()), contacts = listOf(FakeServer.contact("k3", "Cy")), contactsReset = true, cursor = "c2"))
        runner.syncAll()
        assertEquals(listOf("Cy"), names())

        fake.pages = mutableListOf(FakeServer.page(books = listOf(FakeServer.book()), deletedContacts = listOf("k3"), cursor = "c3"))
        runner.syncAll()
        assertEquals(emptyList<String>(), names())
    }

    @Test
    fun anEdit_IsSentAsTheWholeCard_OnTheServersVersion() = runBlocking {
        fake.pages = mutableListOf(FakeServer.page(books = listOf(FakeServer.book()), contacts = listOf(FakeServer.contact("k1", "Ada", version = "77")), contactsReset = true))
        runner.syncAll()

        val current = db.contacts().live(account.id, "k1")!!.data
        val card = VCard.parse(current.vcard)!!
        ContactCard.apply(card, ContactCard.read(card).copy(fullName = "Ada L."))
        changes.updateContact(current.copy(vcard = VCard.write(card)))
        assertEquals(listOf("Ada L."), names()) // shown at once

        fake.pages = mutableListOf(FakeServer.page(books = listOf(FakeServer.book()), cursor = "c2"))
        runner.syncAll()
        val op = fake.pushes.last()["ops"]!!.jsonArray.single().jsonObject
        assertEquals("contact.update", op["op"]!!.jsonPrimitive.content)
        assertEquals("77", op["baseVersion"]!!.jsonPrimitive.content)
        val sent = op["data"]!!.jsonObject["vCard"]!!.jsonPrimitive.content
        assertTrue(sent, "FN:Ada L." in sent && "X-KEEP:me" in sent)
        assertEquals(0, db.outbox().forAccount(account.id).size)
    }

    @Test
    fun aContactCreatedAndDeletedBeforeASync_LeavesNoTrace() = runBlocking {
        fake.pages = mutableListOf(FakeServer.page(books = listOf(FakeServer.book()), contactsReset = true))
        runner.syncAll()

        val card = ContactCard.newCard("new-uid")
        ContactCard.apply(card, ContactCard.read(card).copy(fullName = "Temp"))
        val id = changes.createContact(ContactData("", account.id, FakeServer.BOOK, VCard.write(card), null))
        changes.deleteContact(account.id, id)

        assertTrue(db.outbox().forAccount(account.id).isEmpty())
        assertNull(db.contacts().live(account.id, id))
    }
}
