package org.hyperstarit.twentyfourseven.contacts

import android.provider.ContactsContract.CommonDataKinds.Email
import android.provider.ContactsContract.CommonDataKinds.Event
import android.provider.ContactsContract.CommonDataKinds.Nickname
import android.provider.ContactsContract.CommonDataKinds.Note
import android.provider.ContactsContract.CommonDataKinds.Organization
import android.provider.ContactsContract.CommonDataKinds.Phone
import android.provider.ContactsContract.CommonDataKinds.Photo
import android.provider.ContactsContract.CommonDataKinds.StructuredName
import android.provider.ContactsContract.CommonDataKinds.StructuredPostal
import android.provider.ContactsContract.CommonDataKinds.Website
import android.provider.ContactsContract.Data

/** One row of Android's contacts Data table: its MIME type and columns. */
data class DataRow(val mimeType: String, val values: Map<String, Any?>) {
    fun str(column: String): String? = values[column]?.takeIf { it is String || it is Number }?.toString()?.trim()?.takeIf { it.isNotEmpty() }
    /** The store's data columns are text: a type comes back as "2" as often as 2. */
    fun int(column: String): Int? = when (val v = values[column]) {
        is Number -> v.toInt()
        is String -> v.trim().toIntOrNull()
        else -> null
    }
}

/**
 * [ContactFields] ↔ the data rows of a raw contact in Android's contacts store. Labels map to the
 * store's types where one fits ("mobile" → TYPE_MOBILE) and to a custom label otherwise. Pure:
 * the provider plumbing lives in SystemContacts.
 */
object ProviderContacts {
    /** The rows a contact is written as (without the raw contact id, and without its group membership). */
    fun rows(f: ContactFields, photo: ByteArray?): List<DataRow> = buildList {
        add(
            DataRow(
                StructuredName.CONTENT_ITEM_TYPE,
                mapOf(
                    StructuredName.DISPLAY_NAME to (f.fullName ?: ContactCard.deriveName(f)),
                    StructuredName.PREFIX to f.prefix, StructuredName.GIVEN_NAME to f.givenName,
                    StructuredName.MIDDLE_NAME to f.middleName, StructuredName.FAMILY_NAME to f.familyName,
                    StructuredName.SUFFIX to f.suffix,
                ),
            ),
        )
        f.nickname?.let { add(DataRow(Nickname.CONTENT_ITEM_TYPE, mapOf(Nickname.NAME to it))) }
        if (f.organization != null || f.department != null || f.jobTitle != null) {
            add(
                DataRow(
                    Organization.CONTENT_ITEM_TYPE,
                    mapOf(Organization.COMPANY to f.organization, Organization.DEPARTMENT to f.department, Organization.TITLE to f.jobTitle),
                ),
            )
        }
        f.phones.forEachIndexed { i, p ->
            val (type, label) = phoneType(p.label)
            add(DataRow(Phone.CONTENT_ITEM_TYPE, mapOf(Phone.NUMBER to p.value, Phone.TYPE to type, Phone.LABEL to label, Data.IS_PRIMARY to primary(i))))
        }
        f.emails.forEachIndexed { i, e ->
            val (type, label) = simpleType(e.label, Email.TYPE_HOME, Email.TYPE_WORK, Email.TYPE_OTHER, Email.TYPE_CUSTOM)
            add(DataRow(Email.CONTENT_ITEM_TYPE, mapOf(Email.ADDRESS to e.value, Email.TYPE to type, Email.LABEL to label, Data.IS_PRIMARY to primary(i))))
        }
        for (a in f.addresses) {
            val (type, label) = simpleType(a.label, StructuredPostal.TYPE_HOME, StructuredPostal.TYPE_WORK, StructuredPostal.TYPE_OTHER, StructuredPostal.TYPE_CUSTOM)
            add(
                DataRow(
                    StructuredPostal.CONTENT_ITEM_TYPE,
                    mapOf(
                        StructuredPostal.TYPE to type, StructuredPostal.LABEL to label,
                        StructuredPostal.POBOX to a.poBox, StructuredPostal.NEIGHBORHOOD to a.extended,
                        StructuredPostal.STREET to a.street, StructuredPostal.CITY to a.city, StructuredPostal.REGION to a.region,
                        StructuredPostal.POSTCODE to a.postalCode, StructuredPostal.COUNTRY to a.country,
                    ),
                ),
            )
        }
        for (u in f.urls) {
            val (type, label) = simpleType(u.label, Website.TYPE_HOME, Website.TYPE_WORK, Website.TYPE_OTHER, Website.TYPE_CUSTOM)
            add(DataRow(Website.CONTENT_ITEM_TYPE, mapOf(Website.URL to u.value, Website.TYPE to type, Website.LABEL to label)))
        }
        f.birthday?.let { add(DataRow(Event.CONTENT_ITEM_TYPE, mapOf(Event.START_DATE to it, Event.TYPE to Event.TYPE_BIRTHDAY))) }
        f.note?.let { add(DataRow(Note.CONTENT_ITEM_TYPE, mapOf(Note.NOTE to it))) }
        photo?.let { add(DataRow(Photo.CONTENT_ITEM_TYPE, mapOf(Photo.PHOTO to it))) }
    }

    private fun primary(i: Int) = if (i == 0) 1 else 0

    /**
     * The fields as the rows hold them now. Kinds the store keeps more than one of where the card has
     * one (names, organization, note, birthday) take the first; [previous] fills in what a row can't
     * carry, so it isn't lost.
     */
    fun fields(rows: List<DataRow>, previous: ContactFields): ContactFields {
        val name = rows.firstOrNull { it.mimeType == StructuredName.CONTENT_ITEM_TYPE }
        val org = rows.firstOrNull { it.mimeType == Organization.CONTENT_ITEM_TYPE }
        fun kind(mime: String) = rows.filter { it.mimeType == mime }
        val phones = kind(Phone.CONTENT_ITEM_TYPE).sortedByDescending { it.int(Data.IS_PRIMARY) ?: 0 }
            .mapNotNull { r -> r.str(Phone.NUMBER)?.let { Labeled(it, phoneLabel(r.int(Phone.TYPE), r.str(Phone.LABEL))) } }
        val emails = kind(Email.CONTENT_ITEM_TYPE).sortedByDescending { it.int(Data.IS_PRIMARY) ?: 0 }
            .mapNotNull { r ->
                r.str(Email.ADDRESS)?.let {
                    Labeled(it, simpleLabel(r.int(Email.TYPE), r.str(Email.LABEL), Email.TYPE_HOME, Email.TYPE_WORK, Email.TYPE_CUSTOM, mobile = Email.TYPE_MOBILE))
                }
            }
        val urls = kind(Website.CONTENT_ITEM_TYPE).mapNotNull { r ->
            r.str(Website.URL)?.let { Labeled(it, simpleLabel(r.int(Website.TYPE), r.str(Website.LABEL), Website.TYPE_HOME, Website.TYPE_WORK, Website.TYPE_CUSTOM)) }
        }
        val addresses = kind(StructuredPostal.CONTENT_ITEM_TYPE).map { r ->
            Postal(
                label = simpleLabel(r.int(StructuredPostal.TYPE), r.str(StructuredPostal.LABEL), StructuredPostal.TYPE_HOME, StructuredPostal.TYPE_WORK, StructuredPostal.TYPE_CUSTOM),
                poBox = r.str(StructuredPostal.POBOX), extended = r.str(StructuredPostal.NEIGHBORHOOD),
                // A contacts app that only filled in the one-line address: it goes in as the street.
                street = r.str(StructuredPostal.STREET) ?: r.str(StructuredPostal.FORMATTED_ADDRESS)?.takeIf {
                    listOf(StructuredPostal.CITY, StructuredPostal.POSTCODE, StructuredPostal.COUNTRY, StructuredPostal.REGION).all { c -> r.str(c) == null }
                },
                city = r.str(StructuredPostal.CITY), region = r.str(StructuredPostal.REGION),
                postalCode = r.str(StructuredPostal.POSTCODE), country = r.str(StructuredPostal.COUNTRY),
            )
        }.filterNot { it.isEmpty }
        val birthday = kind(Event.CONTENT_ITEM_TYPE).firstOrNull { it.int(Event.TYPE) == Event.TYPE_BIRTHDAY }?.str(Event.START_DATE)?.let(::birthday)
        val parts = previous.copy(
            prefix = name?.str(StructuredName.PREFIX), givenName = name?.str(StructuredName.GIVEN_NAME), middleName = name?.str(StructuredName.MIDDLE_NAME),
            familyName = name?.str(StructuredName.FAMILY_NAME), suffix = name?.str(StructuredName.SUFFIX),
        )
        // The store always fills in a display name; one made from the parts means "follow them".
        val display = name?.str(StructuredName.DISPLAY_NAME)
        return parts.copy(
            fullName = display,
            nickname = kind(Nickname.CONTENT_ITEM_TYPE).firstOrNull()?.str(Nickname.NAME),
            organization = org?.str(Organization.COMPANY), department = org?.str(Organization.DEPARTMENT), jobTitle = org?.str(Organization.TITLE),
            note = kind(Note.CONTENT_ITEM_TYPE).firstOrNull()?.str(Note.NOTE),
            // A birthday the store wrote in a form we don't read is left as the card had it.
            birthday = if (kind(Event.CONTENT_ITEM_TYPE).none { it.int(Event.TYPE) == Event.TYPE_BIRTHDAY }) null else birthday ?: previous.birthday,
            phones = phones, emails = emails, urls = urls, addresses = addresses,
        )
    }

    /** A birthday as the store writes it ("1990-03-05", "--03-05", "19900305", "1990-03-05T00:00:00Z") → ours. */
    internal fun birthday(s: String): String? {
        val d = s.trim().substringBefore('T')
        Regex("""^(\d{4})-?(\d{2})-?(\d{2})$""").find(d)?.let { m -> return "${m.groupValues[1]}-${m.groupValues[2]}-${m.groupValues[3]}" }
        Regex("""^--(\d{2})-?(\d{2})$""").find(d)?.let { m -> return "--${m.groupValues[1]}-${m.groupValues[2]}" }
        return null
    }

    private fun phoneType(label: String?): Pair<Int, String?> = when (label?.lowercase()) {
        null, "other" -> Phone.TYPE_OTHER to null
        "mobile" -> Phone.TYPE_MOBILE to null
        "home" -> Phone.TYPE_HOME to null
        "work" -> Phone.TYPE_WORK to null
        "main" -> Phone.TYPE_MAIN to null
        "home fax" -> Phone.TYPE_FAX_HOME to null
        "work fax" -> Phone.TYPE_FAX_WORK to null
        "fax" -> Phone.TYPE_OTHER_FAX to null
        "pager" -> Phone.TYPE_PAGER to null
        else -> Phone.TYPE_CUSTOM to label
    }

    private fun phoneLabel(type: Int?, label: String?): String? = when (type) {
        Phone.TYPE_MOBILE -> "mobile"
        Phone.TYPE_HOME -> "home"
        Phone.TYPE_WORK, Phone.TYPE_WORK_MOBILE -> "work"
        Phone.TYPE_MAIN -> "main"
        Phone.TYPE_FAX_HOME -> "home fax"
        Phone.TYPE_FAX_WORK -> "work fax"
        Phone.TYPE_OTHER_FAX -> "fax"
        Phone.TYPE_PAGER, Phone.TYPE_WORK_PAGER -> "pager"
        Phone.TYPE_CUSTOM -> label
        else -> null
    }

    private fun simpleType(label: String?, home: Int, work: Int, other: Int, custom: Int): Pair<Int, String?> = when (label?.lowercase()) {
        null, "other" -> other to null
        "home" -> home to null
        "work" -> work to null
        else -> custom to label
    }

    private fun simpleLabel(type: Int?, label: String?, home: Int, work: Int, custom: Int, mobile: Int? = null): String? = when {
        type == null -> null
        type == home -> "home"
        type == work -> "work"
        type == custom -> label
        mobile != null && type == mobile -> "mobile"
        else -> null
    }
}
