package org.hyperstarit.twentyfourseven.caldav

import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import java.time.Clock
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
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
import org.hyperstarit.twentyfourseven.sync.CalendarItSync
import org.hyperstarit.twentyfourseven.sync.LocalChanges
import org.hyperstarit.twentyfourseven.sync.SyncRunner
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class CardDavSyncTest {
    private class MemorySecrets : SecretStore {
        val passwords = mutableMapOf<String, String>()
        override suspend fun tokens(accountId: String): Tokens? = null
        override suspend fun saveTokens(accountId: String, tokens: Tokens?) = Unit
        override suspend fun deviceId() = "device-1"
        override suspend fun password(accountId: String) = passwords[accountId]
        override suspend fun savePassword(accountId: String, password: String?) {
            if (password == null) passwords.remove(accountId) else passwords[accountId] = password
        }
    }

    private val fake = FakeCalDav()
    private val secrets = MemorySecrets()
    private lateinit var db: AppDatabase
    private lateinit var accounts: Accounts
    private lateinit var changes: LocalChanges
    private lateinit var runner: SyncRunner
    private var contactsOn = true

    @Before
    fun setUp() {
        db = Room.inMemoryDatabaseBuilder(ApplicationProvider.getApplicationContext(), AppDatabase::class.java)
            .allowMainThreadQueries().build()
        val device = object : DeviceInfo {
            override val name = "Test"
            override val appVersion = "0"
        }
        accounts = Accounts(db, secrets, OkHttpClient(), Json { ignoreUnknownKeys = true }, Clock.systemUTC(), device)
        changes = LocalChanges(db, Clock.systemUTC()) {}
        val calDav = CalDavSync(db, { accounts.dav(it) }, Clock.systemUTC(), changes, contactsOn = { contactsOn })
        runner = SyncRunner(db, accounts, CalendarItSync(db, accounts, Clock.systemUTC(), changes), calDav)
        fake.addCalendar("/cal/me/personal/", "Personal", "VEVENT", "VTODO")
        fake.addAddressBook("/card/me/family/", "Family")
        fake.addAddressBook("/card/me/work/", "Work")
    }

    @After
    fun tearDown() {
        db.close()
        fake.server.close()
    }

    private suspend fun add(): AccountEntity = accounts.addCalDav(fake.url(), "me", "pw", pin = null)

    private fun card(uid: String, name: String, extra: String = "") =
        "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:$uid\r\nFN:$name\r\nN:$name;;;;\r\nTEL;TYPE=CELL:+43 1 234\r\n${extra}X-SOCIAL:keep me\r\nEND:VCARD\r\n"

    private suspend fun live(account: AccountEntity) = db.contacts().liveFor(account.id).map { it.data }

    private fun nameOf(c: ContactData) = ContactCard.read(VCard.parse(c.vcard)!!).fullName

    @Test
    fun addressBooksAndCards_AreRead_FromTheSameServer() = runBlocking {
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        fake.put("/card/me/work/", "bob.vcf", card("bob", "Bob"))
        val account = add()
        assertTrue(runner.syncAll())

        assertEquals(listOf("Family", "Work"), db.contacts().books(account.id).map { it.name })
        val contacts = live(account).associateBy(::nameOf)
        assertEquals(setOf("Anna", "Bob"), contacts.keys)
        assertEquals("/card/me/family/", contacts.getValue("Anna").addressBookId)
        assertEquals("\"e1\"", contacts.getValue("Anna").version)
        // The address book home was found once and kept.
        assertTrue(db.dav().account(account.id)!!.addressBookHomeUrl!!.endsWith("/card/me/"))
        // No calendar is mistaken for an address book, nor the other way round.
        assertEquals(listOf("Personal"), db.calendars().forAccount(account.id).map { it.name })
    }

    @Test
    fun withContactsOff_NoAddressBookIsRead() = runBlocking {
        contactsOn = false
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        val account = add()
        assertTrue(runner.syncAll())
        assertTrue(db.contacts().books(account.id).isEmpty())
        assertTrue(fake.requests.none { it.url.encodedPath.startsWith("/card/") })
    }

    @Test
    fun aServerWithoutCardDav_IsFine_AndIsNotAskedAgain() = runBlocking {
        fake.cardDav = false
        val account = add()
        assertTrue(runner.syncAll())
        assertEquals("", db.dav().account(account.id)!!.addressBookHomeUrl)
        val before = fake.requests.size
        assertTrue(runner.syncAll())
        assertTrue(fake.requests.drop(before).none { it.url.encodedPath.contains("carddav") || it.url.encodedPath.startsWith("/principals/") })
    }

    @Test
    fun aServerThatCouldntAnswer_IsAskedAgain() = runBlocking {
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        fake.cardDavDown = true
        val account = add()
        assertTrue(runner.syncAll()) // the calendars are synced all the same
        assertEquals(listOf("Personal"), db.calendars().forAccount(account.id).map { it.name })
        assertNull(db.dav().account(account.id)!!.addressBookHomeUrl)

        fake.cardDavDown = false
        assertTrue(runner.syncAll())
        assertEquals(listOf("Anna"), live(account).map(::nameOf))
    }

    @Test
    fun aServerThatGotCardDavLater_IsAskedAgain_WhenContactsAreTurnedOn() = runBlocking {
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        fake.cardDav = false
        val account = add()
        runner.syncAll()
        fake.cardDav = true
        db.dav().forgetMissingAddressBookHomes()
        assertTrue(runner.syncAll())
        assertEquals(listOf("Anna"), live(account).map(::nameOf))
    }

    @Test
    fun anEdit_IsPutOnTheVersionEdited_AndKeepsWhatTheAppDoesntKnow() = runBlocking {
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        val account = add()
        runner.syncAll()
        val anna = live(account).single()
        val doc = VCard.parse(anna.vcard)!!
        ContactCard.apply(doc, ContactCard.read(doc).copy(fullName = "Anna Maria"))
        changes.updateContact(anna.copy(vcard = VCard.write(doc)))
        runner.syncAll()

        val put = fake.requests.last { it.method == "PUT" }
        assertEquals("\"e1\"", put.headers["If-Match"])
        assertTrue(put.headers["Content-Type"]!!.startsWith("text/vcard"))
        val onServer = fake.ics("/card/me/family/", "anna.vcf")!!
        assertTrue(onServer.contains("FN:Anna Maria"))
        assertTrue(onServer.contains("X-SOCIAL:keep me"))
        assertEquals("Anna Maria", nameOf(live(account).single()))
        assertNull(db.contacts().edit(account.id, anna.id)) // settled
    }

    @Test
    fun created_Moved_AndDeletedContacts_ReachTheServer() = runBlocking {
        val account = add()
        runner.syncAll()
        val doc = ContactCard.newCard("new-1").also { ContactCard.apply(it, ContactCard.read(it).copy(fullName = "Carla")) }
        val id = changes.createContact(ContactData("", account.id, "/card/me/family/", VCard.write(doc), null))
        runner.syncAll()
        assertEquals("*", fake.requests.last { it.method == "PUT" }.headers["If-None-Match"])
        assertNotNull(fake.ics("/card/me/family/", "new-1.vcf"))

        // To the other address book: created there, gone here.
        changes.updateContact(live(account).single().copy(addressBookId = "/card/me/work/"))
        runner.syncAll()
        assertNull(fake.ics("/card/me/family/", "new-1.vcf"))
        assertNotNull(fake.ics("/card/me/work/", "new-1.vcf"))
        assertEquals(id, live(account).single().id)

        changes.deleteContact(account.id, id)
        runner.syncAll()
        assertNull(fake.ics("/card/me/work/", "new-1.vcf"))
        assertTrue(live(account).isEmpty())
    }

    @Test
    fun aChangeMadeElsewhereFirst_WinsAndTheUserIsTold() = runBlocking {
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        val account = add()
        runner.syncAll()
        val anna = live(account).single()
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna on the web"))
        changes.updateContact(anna.copy(vcard = card("anna", "Mine")))
        runner.syncAll()

        assertEquals("Anna on the web", nameOf(live(account).single()))
        val notice = db.notices().observeAll().first().single()
        assertEquals("conflict", notice.kind)
        assertEquals("Mine", notice.title) // titled after the contact as edited
        changes.reapply(notice.id)
        runner.syncAll()
        assertTrue(fake.ics("/card/me/family/", "anna.vcf")!!.contains("FN:Mine"))
    }

    @Test
    fun changesOnTheServer_AreFollowed_ByToken_AndWithoutTokens() = runBlocking {
        for (tokens in listOf(true, false)) {
            fake.supportsSync = tokens
            fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
            fake.put("/card/me/family/", "bob.vcf", card("bob", "Bob"))
            val account = add()
            runner.syncAll()
            fake.remove("/card/me/family/", "bob.vcf")
            fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna B."))
            runner.syncAll()
            assertEquals(listOf("Anna B."), live(account).map(::nameOf))
            accounts.remove(account.id)
            fake.remove("/card/me/family/", "anna.vcf")
        }
    }

    @Test
    fun removingTheAccount_LeavesNoContactsBehind() = runBlocking {
        fake.put("/card/me/family/", "anna.vcf", card("anna", "Anna"))
        val account = add()
        runner.syncAll()
        accounts.remove(account.id)
        assertTrue(live(account).isEmpty())
        assertTrue(db.contacts().books(account.id).isEmpty())
        assertTrue(db.dav().addressBooks(account.id).isEmpty())
        assertNull(db.dav().card(account.id, "anything"))
    }
}
