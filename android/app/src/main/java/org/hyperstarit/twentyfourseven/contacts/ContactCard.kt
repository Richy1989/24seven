package org.hyperstarit.twentyfourseven.contacts

import java.util.Base64

/** An email address, phone number or web address with its label ("home", "mobile", custom text, or null). */
data class Labeled(val value: String, val label: String? = null)

data class Postal(
    val label: String? = null,
    val poBox: String? = null,
    val extended: String? = null,
    val street: String? = null,
    val city: String? = null,
    val region: String? = null,
    val postalCode: String? = null,
    val country: String? = null,
) {
    val isEmpty: Boolean get() = listOf(poBox, extended, street, city, region, postalCode, country).all { it.isNullOrBlank() }
}

/** The fields of a contact the phone's contacts app edits; the rest of the vCard is kept. */
data class ContactFields(
    val fullName: String? = null,
    val prefix: String? = null,
    val givenName: String? = null,
    val middleName: String? = null,
    val familyName: String? = null,
    val suffix: String? = null,
    val nickname: String? = null,
    val organization: String? = null,
    val department: String? = null,
    val jobTitle: String? = null,
    /** "YYYY-MM-DD", or "--MM-DD" without a year. */
    val birthday: String? = null,
    val note: String? = null,
    val emails: List<Labeled> = emptyList(),
    val phones: List<Labeled> = emptyList(),
    val urls: List<Labeled> = emptyList(),
    val addresses: List<Postal> = emptyList(),
)

/**
 * Between a vCard and [ContactFields] — the same rules as the server's ContactCard: [read] takes
 * the fields out, [apply] writes back only fields whose value changed, and a list item that
 * stayed keeps its line as it was (parameters, PREF, Apple label group).
 */
object ContactCard {
    const val PRODID = "-//24seven//Android//EN"

    /** A group card: vCard 4.0's KIND, or the X- property Apple's clients write in 3.0. As on the server. */
    fun isGroup(card: VCardDoc): Boolean =
        (card.all("KIND") + card.all("X-ADDRESSBOOKSERVER-KIND")).any { it.value.trim().equals("group", ignoreCase = true) }

    fun newCard(uid: String): VCardDoc = VCardDoc(
        mutableListOf(
            VProperty(null, "VERSION", value = "3.0"),
            VProperty(null, "PRODID", value = PRODID),
            VProperty(null, "UID", value = VCard.escape(uid)),
        ),
    )

    // --------------------------------------------------------------- reading

    fun read(doc: VCardDoc): ContactFields {
        val n = doc.first("N")?.components.orEmpty()
        val org = doc.first("ORG")?.components.orEmpty()
        return ContactFields(
            fullName = blank(doc.first("FN")?.text),
            familyName = blank(n.getOrNull(0)),
            givenName = blank(n.getOrNull(1)),
            middleName = blank(n.getOrNull(2)),
            prefix = blank(n.getOrNull(3)),
            suffix = blank(n.getOrNull(4)),
            nickname = blank(doc.first("NICKNAME")?.text),
            organization = blank(org.getOrNull(0)),
            department = blank(org.getOrNull(1)),
            jobTitle = blank(doc.first("TITLE")?.text),
            birthday = doc.first("BDAY")?.let(::readBirthday),
            note = blank(doc.first("NOTE")?.text),
            emails = values(doc, "EMAIL").map { it.first },
            phones = values(doc, "TEL").map { it.first },
            urls = values(doc, "URL").map { it.first },
            addresses = addresses(doc).map { it.first },
        )
    }

    private fun blank(s: String?): String? = s?.trim()?.takeIf { it.isNotEmpty() }

    /** A property with the Apple label lines of its group (itemN.X-ABLabel), which move with it. */
    private class Unit<T>(val item: T, val property: VProperty, val siblings: List<VProperty>)

    private fun <T> Unit<T>.pair() = item to this

    private fun values(doc: VCardDoc, name: String): List<Pair<Labeled, Unit<Labeled>>> {
        val units = doc.all(name).mapNotNull { p ->
            var v = p.text.trim()
            if (name == "TEL" && v.startsWith("tel:", ignoreCase = true)) v = v.substring(4)
            if (v.isEmpty()) return@mapNotNull null
            val siblings = siblings(doc, p)
            Unit(Labeled(v, readLabel(name, p, siblings)), p, siblings)
        }
        return preferredFirst(units).map { it.pair() }
    }

    private fun addresses(doc: VCardDoc): List<Pair<Postal, Unit<Postal>>> {
        val units = doc.all("ADR").mapNotNull { p ->
            val c = p.components
            val siblings = siblings(doc, p)
            val a = Postal(
                label = readLabel("ADR", p, siblings),
                poBox = blank(c.getOrNull(0)), extended = blank(c.getOrNull(1)), street = blank(c.getOrNull(2)),
                city = blank(c.getOrNull(3)), region = blank(c.getOrNull(4)), postalCode = blank(c.getOrNull(5)),
                country = blank(c.getOrNull(6)),
            )
            if (a.isEmpty) null else Unit(a, p, siblings)
        }
        return preferredFirst(units).map { it.pair() }
    }

    private fun siblings(doc: VCardDoc, p: VProperty): List<VProperty> {
        val group = p.group ?: return emptyList()
        return doc.properties.filter { it !== p && it.group == group && it.name.startsWith("X-AB", ignoreCase = true) }
    }

    private fun <T> preferredFirst(units: List<Unit<T>>): List<Unit<T>> {
        val preferred = units.withIndex()
            .map { (i, u) -> Triple(u, i, pref(u.property)) }
            .filter { it.third < Int.MAX_VALUE }
            .minWithOrNull(compareBy({ it.third }, { it.second }))?.first
        if (preferred == null || units.first() === preferred) return units
        return listOf(preferred) + units.filter { it !== preferred }
    }

    private fun pref(p: VProperty): Int {
        if ("pref" in p.types()) return 1
        return p.params.filter { it.first.equals("PREF", true) }.mapNotNull { it.second.toIntOrNull() }.minOrNull() ?: Int.MAX_VALUE
    }

    private val noLabelTypes = setOf("pref", "voice", "internet", "x400", "msg", "text", "x-internet", "postal", "parcel", "dom", "intl")

    private fun readLabel(name: String, p: VProperty, siblings: List<VProperty>): String? {
        val types = p.types()
        if (name == "TEL") {
            if ("fax" in types) return if ("home" in types) "home fax" else if ("work" in types) "work fax" else "fax"
            if ("cell" in types || "iphone" in types) return "mobile"
            if ("pager" in types) return "pager"
            if ("main" in types) return "main"
        }
        if ("home" in types) return "home"
        if ("work" in types) return "work"
        siblings.firstOrNull { it.name == "X-ABLABEL" }?.let { return appleLabel(it.text) }
        return (types - noLabelTypes).firstOrNull { !it.startsWith("x-") }
    }

    private fun appleLabel(text: String): String? {
        var t = text.trim()
        if (t.startsWith("_\$!<") && t.endsWith(">!\$_")) {
            t = when (val inner = t.substring(4, t.length - 4).lowercase()) {
                "homefax" -> "home fax"
                "workfax" -> "work fax"
                else -> inner
            }
        }
        return blank(t)
    }

    private fun readBirthday(p: VProperty): String? {
        if (p.hasParam("VALUE", "text")) return null
        var v = p.value.trim().substringBefore('T')
        if (v.startsWith("--")) {
            val md = v.substring(2).replace("-", "")
            return if (md.length == 4 && valid(2000, md.substring(0, 2), md.substring(2))) "--${md.substring(0, 2)}-${md.substring(2)}" else null
        }
        v = v.replace("-", "")
        if (v.length != 8 || !v.all(Char::isDigit)) return null
        val year = v.substring(0, 4)
        val (m, d) = v.substring(4, 6) to v.substring(6)
        if (p.param("X-APPLE-OMIT-YEAR") == year) return if (valid(2000, m, d)) "--$m-$d" else null
        return if (valid(year.toInt(), m, d)) "$year-$m-$d" else null
    }

    private fun valid(year: Int, month: String, day: String): Boolean {
        val m = month.toIntOrNull() ?: return false
        val d = day.toIntOrNull() ?: return false
        if (year !in 1..9999 || m !in 1..12 || d < 1) return false
        return d <= java.time.YearMonth.of(year, m).lengthOfMonth()
    }

    // --------------------------------------------------------------- writing

    /** Writes each field of [wanted] that differs from what [doc] holds. */
    fun apply(doc: VCardDoc, wanted: ContactFields) {
        val have = read(doc)
        val v4 = doc.isV4
        val fullName = wanted.fullName?.takeIf { it.isNotBlank() } ?: deriveName(wanted)
        if (have.fullName != fullName) doc.set("FN", fullName?.let(VCard::escape))
        if (have.familyName != wanted.familyName || have.givenName != wanted.givenName || have.middleName != wanted.middleName ||
            have.prefix != wanted.prefix || have.suffix != wanted.suffix || doc.first("N") == null
        ) {
            doc.set("N", VCard.joinComponents(listOf(wanted.familyName, wanted.givenName, wanted.middleName, wanted.prefix, wanted.suffix)))
        }
        if (have.nickname != wanted.nickname) doc.set("NICKNAME", wanted.nickname?.let(VCard::escape))
        if (have.organization != wanted.organization || have.department != wanted.department) {
            // Units below the department (ORG:Company;Dept;Team) are kept.
            val parts = (doc.first("ORG")?.components ?: emptyList()).toMutableList()
            while (parts.size < 2) parts += ""
            parts[0] = wanted.organization ?: ""
            parts[1] = wanted.department ?: ""
            while (parts.size > 1 && parts.last().isEmpty()) parts.removeAt(parts.size - 1)
            doc.set("ORG", if (parts.all { it.isEmpty() }) null else VCard.joinComponents(parts))
        }
        if (have.jobTitle != wanted.jobTitle) doc.set("TITLE", wanted.jobTitle?.let(VCard::escape))
        if (have.note != wanted.note) doc.set("NOTE", wanted.note?.let(VCard::escape))
        if (have.birthday != wanted.birthday) {
            doc.removeAll("BDAY")
            wanted.birthday?.let { doc.properties += birthdayLine(it, v4) }
        }
        applyList(doc, "EMAIL", values(doc, "EMAIL").map { it.second }, wanted.emails.clean(), ::sameValue,
            { VProperty(null, "EMAIL", value = VCard.escape(it.value)) }, { it.label }, v4)
        applyList(doc, "TEL", values(doc, "TEL").map { it.second }, wanted.phones.clean(), ::sameValue,
            { VProperty(null, "TEL", value = it.value) }, { it.label }, v4)
        applyList(doc, "URL", values(doc, "URL").map { it.second }, wanted.urls.clean(), ::sameValue,
            { VProperty(null, "URL", value = it.value) }, { it.label }, v4)
        applyList(doc, "ADR", addresses(doc).map { it.second }, wanted.addresses.filterNot { it.isEmpty }, ::sameAddress,
            { VProperty(null, "ADR", value = VCard.joinComponents(listOf(it.poBox, it.extended, it.street, it.city, it.region, it.postalCode, it.country))) },
            { it.label }, v4)
    }

    private fun List<Labeled>.clean() = map { Labeled(it.value.trim(), it.label?.trim()?.takeIf(String::isNotEmpty)) }.filter { it.value.isNotEmpty() }

    /** A missing label and "other" are one: a phone's contacts app can't tell them apart. */
    private fun sameLabel(a: String?, b: String?): Boolean {
        fun norm(l: String?) = l?.lowercase()?.takeIf { it != "other" }
        return norm(a) == norm(b)
    }

    private fun sameValue(a: Labeled, b: Labeled) = a.value == b.value && sameLabel(a.label, b.label)

    private fun sameAddress(a: Postal, b: Postal) = sameLabel(a.label, b.label) && a.copy(label = null) == b.copy(label = null)

    private fun <T> applyList(
        doc: VCardDoc, name: String, have: List<Unit<T>>, wanted: List<T>, same: (T, T) -> Boolean,
        create: (T) -> VProperty, label: (T) -> String?, v4: Boolean,
    ) {
        if (have.size == wanted.size && have.zip(wanted).all { (h, w) -> same(h.item, w) }) return
        var at = doc.properties.indexOfFirst { it.name == name }
        for (p in doc.all(name)) {
            val sib = siblings(doc, p)
            doc.properties.remove(p)
            doc.properties.removeAll { s -> sib.any { it === s } }
        }
        at = if (at < 0) doc.properties.size else at.coerceAtMost(doc.properties.size)
        val pool = have.toMutableList()
        for (item in wanted) {
            val kept = pool.firstOrNull { same(it.item, item) }
            val lines = if (kept != null) {
                pool.remove(kept)
                listOf(kept.property) + kept.siblings
            } else {
                labelled(doc, create(item), name, label(item), v4)
            }
            doc.properties.addAll(at, lines)
            at += lines.size
        }
    }

    private fun labelled(doc: VCardDoc, p: VProperty, name: String, label: String?, v4: Boolean): List<VProperty> {
        val l = label?.lowercase()
        var types = when {
            l == null || l == "other" -> emptyList()
            name == "TEL" && l == "mobile" -> listOf("CELL")
            name == "TEL" && l == "fax" -> listOf("FAX")
            name == "TEL" && l == "home fax" -> listOf("HOME", "FAX")
            name == "TEL" && l == "work fax" -> listOf("WORK", "FAX")
            name == "TEL" && l == "pager" -> listOf("PAGER")
            name == "TEL" && l == "main" -> listOf("MAIN")
            l == "home" -> listOf("HOME")
            l == "work" -> listOf("WORK")
            else -> emptyList()
        }
        val known = label == null || types.isNotEmpty()
        if (name == "EMAIL" && !v4) types = listOf("INTERNET") + types
        if (types.isNotEmpty()) p.params += "TYPE" to types.joinToString(",") { if (v4) it.lowercase() else it }
        if (known) return listOf(p)
        val group = nextGroup(doc)
        p.group = group
        val text = if (l == "other") "_\$!<Other>!\$_" else label!!
        return listOf(p, VProperty(group, "X-ABLABEL", value = VCard.escape(text)))
    }

    private fun nextGroup(doc: VCardDoc): String {
        val used = doc.properties.mapNotNull { it.group?.lowercase() }.toSet()
        return generateSequence(1) { it + 1 }.map { "item$it" }.first { it !in used }
    }

    private fun birthdayLine(b: String, v4: Boolean): VProperty {
        if (b.startsWith("--")) {
            val md = b.substring(2).replace("-", "")
            return if (v4) {
                VProperty(null, "BDAY", value = "--$md")
            } else {
                // 3.0 has no date without a year: Apple's marker year, which iOS, macOS and DAVx⁵ read.
                VProperty(null, "BDAY", mutableListOf("X-APPLE-OMIT-YEAR" to "1604"), "1604-${md.substring(0, 2)}-${md.substring(2)}")
            }
        }
        return VProperty(null, "BDAY", value = if (v4) b.replace("-", "") else b)
    }

    /** The name a card shows when it has no FN: the name parts, else nickname, organization, email, phone. */
    fun deriveName(f: ContactFields): String? =
        listOf(f.prefix, f.givenName, f.middleName, f.familyName, f.suffix).mapNotNull(::blank).joinToString(" ").takeIf { it.isNotEmpty() }
            ?: blank(f.nickname) ?: blank(f.organization) ?: f.emails.firstOrNull()?.value ?: f.phones.firstOrNull()?.value

    // --------------------------------------------------------------- photos

    /** The embedded picture's bytes, or null (a picture given by URL isn't fetched). */
    fun photo(doc: VCardDoc): ByteArray? {
        for (p in doc.all("PHOTO")) {
            val v = p.value.trim()
            val data = when {
                v.startsWith("data:", ignoreCase = true) -> v.substringAfter(',', "").takeIf { v.substringBefore(',').endsWith(";base64", true) }
                p.hasParam("ENCODING", "b") || p.hasParam("ENCODING", "BASE64") -> v
                else -> null
            } ?: continue
            val bytes = runCatching { Base64.getMimeDecoder().decode(data.filterNot(Char::isWhitespace)) }.getOrNull() ?: continue
            if (imageType(bytes) != null) return bytes
        }
        return null
    }

    fun setPhoto(doc: VCardDoc, bytes: ByteArray?) {
        val at = doc.properties.indexOfFirst { it.name == "PHOTO" }
        doc.removeAll("PHOTO")
        val type = bytes?.let(::imageType) ?: return
        val b64 = Base64.getEncoder().encodeToString(bytes)
        val line = if (doc.isV4) {
            VProperty(null, "PHOTO", value = "data:$type;base64,$b64")
        } else {
            VProperty(null, "PHOTO", mutableListOf("ENCODING" to "b", "TYPE" to type.removePrefix("image/").uppercase()), b64)
        }
        doc.properties.add(if (at < 0) doc.properties.size else at, line)
    }

    fun imageType(b: ByteArray): String? = when {
        b.size >= 3 && b[0] == 0xFF.toByte() && b[1] == 0xD8.toByte() && b[2] == 0xFF.toByte() -> "image/jpeg"
        b.size >= 8 && b[0] == 0x89.toByte() && b[1] == 'P'.code.toByte() && b[2] == 'N'.code.toByte() && b[3] == 'G'.code.toByte() -> "image/png"
        b.size >= 6 && String(b, 0, 6, Charsets.US_ASCII).let { it == "GIF87a" || it == "GIF89a" } -> "image/gif"
        b.size >= 12 && String(b, 0, 4, Charsets.US_ASCII) == "RIFF" && String(b, 8, 4, Charsets.US_ASCII) == "WEBP" -> "image/webp"
        else -> null
    }
}
