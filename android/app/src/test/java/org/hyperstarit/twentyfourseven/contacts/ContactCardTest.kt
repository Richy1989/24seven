package org.hyperstarit.twentyfourseven.contacts

import android.provider.ContactsContract.CommonDataKinds.Phone
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** vCards as phones and servers write them; edits that keep what the app doesn't model. */
class ContactCardTest {
    private val apple = listOf(
        "BEGIN:VCARD", "VERSION:3.0", "PRODID:-//Apple Inc.//iPhone OS 18.1//EN", "N:Müller;Anna;Maria;Dr.;",
        "FN:Dr. Anna Müller", "ORG:Acme\\, Inc.;Research;Lab 3", "TITLE:Chief",
        "EMAIL;type=INTERNET;type=WORK;type=pref:anna@acme.example", "EMAIL;type=INTERNET;type=HOME:anna@home.example",
        "item1.TEL:+43 1 234", "item1.X-ABLabel:Werkstatt", "TEL;type=CELL;type=VOICE:+43 660 1",
        "item2.ADR;type=HOME:;;Hauptstr. 1;Wien;;1010;Austria", "item2.X-ABADR:at",
        "BDAY;X-APPLE-OMIT-YEAR=1604:1604-03-15", "NOTE:line one\\nline two",
        "X-SOCIALPROFILE;type=mastodon:https://social.example/@anna", "PHOTO;ENCODING=b;TYPE=JPEG:/9j/4AAQSkZJRgABAQ==",
        "UID:apple-1", "END:VCARD",
    ).joinToString("\r\n", postfix = "\r\n")

    @Test
    fun anAppleCard_ReadsItsFields() {
        val doc = VCard.parse(apple)!!
        val f = ContactCard.read(doc)

        assertEquals("Dr. Anna Müller", f.fullName)
        assertEquals(listOf("Anna", "Maria", "Müller", "Dr."), listOf(f.givenName, f.middleName, f.familyName, f.prefix))
        assertEquals("Acme, Inc." to "Research", f.organization to f.department)
        assertEquals("--03-15", f.birthday)
        assertEquals("line one\nline two", f.note)
        assertEquals(listOf("anna@acme.example:work", "anna@home.example:home"), f.emails.map { "${it.value}:${it.label}" })
        assertEquals(listOf("+43 1 234:Werkstatt", "+43 660 1:mobile"), f.phones.map { "${it.value}:${it.label}" })
        assertEquals("Wien", f.addresses.single().city)
        assertEquals("apple-1", doc.uid)
        assertTrue(ContactCard.photo(doc) != null)
    }

    @Test
    fun anEdit_ChangesOnlyWhatChanged() {
        val doc = VCard.parse(apple)!!
        val f = ContactCard.read(doc)

        ContactCard.apply(doc, f.copy(phones = listOf(f.phones[0], Labeled("+43 660 2", "mobile"), Labeled("9", "Boat"))))
        val written = VCard.write(doc)

        assertTrue(written, "ORG:Acme\\, Inc.;Research;Lab 3" in written)
        assertTrue(written, "EMAIL;TYPE=INTERNET;TYPE=WORK;TYPE=pref:anna@acme.example" in written)
        assertTrue(written, "item1.TEL:+43 1 234\r\nitem1.X-ABLABEL:Werkstatt" in written)
        assertTrue(written, "TEL;TYPE=CELL:+43 660 2" in written)
        assertTrue(written, "+43 660 1" !in written)
        assertTrue(written, "X-SOCIALPROFILE;TYPE=mastodon:https://social.example/@anna" in written)
        assertTrue(written, "BDAY;X-APPLE-OMIT-YEAR=1604:1604-03-15" in written)
        val again = ContactCard.read(VCard.parse(written)!!)
        assertEquals("Boat", again.phones.single { it.value == "9" }.label)
        assertEquals(f.copy(phones = again.phones), again)
    }

    @Test
    fun theSameFields_LeaveTheCardAsItWas() {
        val doc = VCard.parse(apple)!!
        val before = VCard.write(doc)
        ContactCard.apply(doc, ContactCard.read(doc))
        assertEquals(before, VCard.write(doc))
    }

    @Test
    fun birthdaysAndPhotos_AreWrittenForTheCardsVersion() {
        val v3 = ContactCard.newCard("x")
        ContactCard.apply(v3, ContactFields(fullName = "A", birthday = "--02-29"))
        assertTrue("BDAY;X-APPLE-OMIT-YEAR=1604:1604-02-29" in VCard.write(v3))
        assertEquals("--02-29", ContactCard.read(v3).birthday)

        val jpeg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 1, 2, 3)
        ContactCard.setPhoto(v3, jpeg)
        assertArrayEquals(jpeg, ContactCard.photo(VCard.parse(VCard.write(v3))!!))
        ContactCard.setPhoto(v3, "not an image".toByteArray())
        assertNull(ContactCard.photo(v3))
    }

    @Test
    fun longLinesFold_AndValuesCantAddLines() {
        val doc = ContactCard.newCard("x")
        ContactCard.apply(doc, ContactFields(fullName = "A", note = "ü€😀a".repeat(60)))
        doc.properties += VProperty(null, "X-EVIL", value = "a\r\nUID:taken")
        val written = VCard.write(doc)
        assertTrue(written.split("\r\n").all { it.toByteArray().size <= 75 })
        val back = VCard.parse(written)!!
        assertEquals("x", back.uid)
        assertEquals("ü€😀a".repeat(60), ContactCard.read(back).note)
    }

    @Test
    fun theStoresRows_GiveTheFieldsBack() {
        val f = ContactCard.read(VCard.parse(apple)!!)
        val rows = ProviderContacts.rows(f, photo = null)

        val mobile = rows.single { it.mimeType == Phone.CONTENT_ITEM_TYPE && it.str(Phone.NUMBER) == "+43 660 1" }
        assertEquals(Phone.TYPE_MOBILE, mobile.values[Phone.TYPE])
        assertEquals("Werkstatt", rows.single { it.str(Phone.NUMBER) == "+43 1 234" }.values[Phone.LABEL])
        assertEquals(f, ProviderContacts.fields(rows, f))
    }

    @Test
    fun theStoresTextColumns_ReadAsTheirTypes() {
        // The store's data columns are text: what it hands back is "2", not 2.
        val f = ContactCard.read(VCard.parse(apple)!!)
        val asText = ProviderContacts.rows(f, photo = null).map { r ->
            r.copy(values = r.values.mapValues { (_, v) -> if (v is Number) v.toString() else v })
        }
        assertEquals(f, ProviderContacts.fields(asText, f))
    }

    @Test
    fun aNameChangedInTheContactsApp_ChangesTheShownName() {
        val doc = VCard.parse(apple)!!
        val f = ContactCard.read(doc)
        val rows = ProviderContacts.rows(f, null).map {
            if (it.mimeType.endsWith("name")) {
                it.copy(values = it.values + mapOf("data2" to "Annika", "data1" to "Dr. Annika Maria Müller"))
            } else {
                it
            }
        }
        ContactCard.apply(doc, ProviderContacts.fields(rows, f))
        assertEquals("Dr. Annika Maria Müller", ContactCard.read(doc).fullName)
        assertEquals("Annika", ContactCard.read(doc).givenName)
    }
}
