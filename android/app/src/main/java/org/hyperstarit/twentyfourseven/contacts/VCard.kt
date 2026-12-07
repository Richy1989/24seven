package org.hyperstarit.twentyfourseven.contacts

/**
 * vCard (RFC 6350 / 2426) as a list of property lines, kept as written — like [org.hyperstarit.twentyfourseven.caldav.ICal]
 * for calendars, but with what vCards add: groups (`item1.TEL`, Apple's custom labels) and bare
 * 2.1 parameters. A card is parsed, the few properties the app owns are replaced, and everything
 * else is written back exactly as it came. Nothing here throws on outside input.
 *
 * Parameter values are kept raw: a list (`TYPE=HOME,VOICE`) stays one value; [VProperty.types]
 * reads it split.
 */
class VProperty(
    var group: String?,
    val name: String,
    val params: MutableList<Pair<String, String>> = mutableListOf(),
    var value: String,
) {
    fun param(key: String): String? = params.firstOrNull { it.first.equals(key, ignoreCase = true) }?.second

    fun setParam(key: String, v: String?) {
        params.removeAll { it.first.equals(key, ignoreCase = true) }
        if (v != null) params += key.uppercase() to v
    }

    /** Every TYPE, lower case, however it was written (TYPE=a,b; TYPE=a;TYPE=b; bare 2.1 values). */
    fun types(): Set<String> = params.filter { it.first.equals("TYPE", ignoreCase = true) }
        .flatMap { it.second.split(',') }.map { it.trim().lowercase() }.filter { it.isNotEmpty() }.toSet()

    fun hasParam(key: String, v: String): Boolean = params.any {
        it.first.equals(key, ignoreCase = true) && it.second.split(',').any { x -> x.trim().equals(v, ignoreCase = true) }
    }

    /** The value as text. */
    val text: String get() = VCard.unescape(value)

    /** The value's ';'-separated parts, each unescaped (N, ADR, ORG). */
    val components: List<String> get() = VCard.splitRaw(value, ';').map(VCard::unescape)
}

class VCardDoc(val properties: MutableList<VProperty> = mutableListOf()) {
    val version: String get() = first("VERSION")?.value?.trim()?.takeIf { it.isNotEmpty() } ?: "3.0"

    val isV4: Boolean get() = version.startsWith("4")

    val uid: String? get() = first("UID")?.text?.trim()?.takeIf { it.isNotEmpty() }

    fun first(name: String): VProperty? = properties.firstOrNull { it.name.equals(name, ignoreCase = true) }

    fun all(name: String): List<VProperty> = properties.filter { it.name.equals(name, ignoreCase = true) }

    fun removeAll(name: String) {
        properties.removeAll { it.name.equals(name, ignoreCase = true) }
    }

    /** One property: replaces the first's value (keeping its parameters), drops the rest; null removes it. */
    fun set(name: String, value: String?) {
        if (value == null) return removeAll(name)
        val first = first(name)
        if (first == null) {
            properties += VProperty(null, name.uppercase(), mutableListOf(), value)
            return
        }
        first.value = value
        properties.removeAll { it !== first && it.name.equals(name, ignoreCase = true) }
    }
}

object VCard {
    private const val MAX_PROPERTIES = 1000

    /** The first card in [text] (cards nested in it are dropped), or null when there is none. */
    fun parse(text: String): VCardDoc? {
        var doc: VCardDoc? = null
        var depth = 0
        for (line in unfold(text)) {
            val p = parseLine(line) ?: continue
            val marker = p.value.trim().equals("VCARD", ignoreCase = true)
            when {
                p.name == "BEGIN" && marker -> {
                    depth++
                    if (depth == 1 && doc == null) doc = VCardDoc()
                }
                p.name == "END" && marker -> {
                    if (depth == 1 && doc != null) return doc
                    depth = (depth - 1).coerceAtLeast(0)
                }
                depth == 1 && doc != null && doc.properties.size < MAX_PROPERTIES -> doc.properties += p
            }
        }
        return null
    }

    fun write(doc: VCardDoc): String = buildString {
        append("BEGIN:VCARD\r\n")
        fold(lineOf(VProperty(null, "VERSION", mutableListOf(), doc.version)), this)
        for (p in doc.properties) {
            if (p.name == "VERSION" || p.name == "BEGIN" || p.name == "END") continue
            fold(lineOf(p), this)
        }
        append("END:VCARD\r\n")
    }

    private fun lineOf(p: VProperty): String = buildString {
        p.group?.let { append(it).append('.') }
        append(p.name)
        for ((k, v) in p.params) {
            val encoded = clean(v.replace("^", "^^").replace("\n", "^n").replace("\"", "^'"))
            append(';').append(k.uppercase()).append('=')
            append(if (encoded.any { it == ':' || it == ';' }) "\"$encoded\"" else encoded)
        }
        append(':').append(clean(p.value))
    }

    /** A value never breaks a line or carries other control characters. */
    private fun clean(v: String): String = buildString {
        for (ch in v.replace("\r\n", "\n")) when {
            ch == '\n' || ch == '\r' -> append("\\n")
            ch == '\t' || !ch.isISOControl() -> append(ch)
        }
    }

    private fun fold(line: String, out: StringBuilder) {
        var octets = 0
        var i = 0
        while (i < line.length) {
            val cp = line.codePointAt(i)
            val size = when {
                cp < 0x80 -> 1
                cp < 0x800 -> 2
                cp < 0x10000 -> 3
                else -> 4
            }
            if (octets + size > 75) {
                out.append("\r\n ")
                octets = 1
            }
            out.appendCodePoint(cp)
            octets += size
            i += Character.charCount(cp)
        }
        out.append("\r\n")
    }

    private fun unfold(text: String): List<String> {
        val lines = ArrayList<String>()
        for (raw in text.replace("\r\n", "\n").replace('\r', '\n').split('\n')) {
            if ((raw.startsWith(' ') || raw.startsWith('\t')) && lines.isNotEmpty()) {
                lines[lines.size - 1] = lines.last() + raw.substring(1)
            } else if (raw.isNotEmpty()) {
                lines += raw
            }
        }
        return lines
    }

    /** `[group.]NAME;KEY=VALUE;BARE:value` — null for a line that isn't one. */
    internal fun parseLine(line: String): VProperty? {
        var quoted = false
        var colon = -1
        for (i in line.indices) {
            val ch = line[i]
            if (ch == '"') quoted = !quoted
            else if (ch == ':' && !quoted) {
                colon = i
                break
            }
        }
        if (colon <= 0) return null
        val parts = splitOutsideQuotes(line.substring(0, colon), ';')
        var name = parts.first().trim()
        var group: String? = null
        val dot = name.indexOf('.')
        if (dot >= 0) {
            group = name.substring(0, dot)
            name = name.substring(dot + 1)
        }
        fun ok(s: String) = s.isNotEmpty() && s.all { it.isLetterOrDigit() || it == '-' || it == '_' }
        if (!ok(name) || (group != null && !ok(group))) return null
        val params = parts.drop(1).mapNotNull { part ->
            val eq = part.indexOf('=')
            if (eq < 0) {
                val bare = part.trim()
                when {
                    bare.isEmpty() -> null
                    bare.uppercase() in setOf("QUOTED-PRINTABLE", "BASE64", "B", "8BIT", "7BIT") -> "ENCODING" to bare
                    else -> "TYPE" to bare
                }
            } else {
                val key = part.substring(0, eq).trim().uppercase()
                val value = splitOutsideQuotes(part.substring(eq + 1), ',').joinToString(",") { caretDecode(it.trim().removeSurrounding("\"")) }
                if (key.isEmpty()) null else key to value
            }
        }.toMutableList()
        return VProperty(group, name.uppercase(), params, line.substring(colon + 1))
    }

    private fun caretDecode(s: String): String {
        if ('^' !in s) return s
        val out = StringBuilder()
        var i = 0
        while (i < s.length) {
            if (s[i] == '^' && i + 1 < s.length && s[i + 1] in "nN'^") {
                out.append(when (s[i + 1]) { 'n', 'N' -> '\n'; '\'' -> '"'; else -> '^' })
                i += 2
            } else {
                out.append(s[i++])
            }
        }
        return out.toString()
    }

    private fun splitOutsideQuotes(s: String, sep: Char): List<String> {
        val out = ArrayList<String>()
        val cur = StringBuilder()
        var quoted = false
        for (ch in s) {
            when {
                ch == '"' -> { quoted = !quoted; cur.append(ch) }
                ch == sep && !quoted -> { out += cur.toString(); cur.clear() }
                else -> cur.append(ch)
            }
        }
        out += cur.toString()
        return out
    }

    /** Splits on [sep] where it isn't escaped, escapes left in place. */
    fun splitRaw(value: String, sep: Char): List<String> {
        val out = ArrayList<String>()
        var start = 0
        var i = 0
        while (i < value.length) {
            if (value[i] == '\\') i++
            else if (value[i] == sep) {
                out += value.substring(start, i)
                start = i + 1
            }
            i++
        }
        out += value.substring(start.coerceAtMost(value.length))
        return out
    }

    fun unescape(v: String): String {
        if ('\\' !in v) return v
        val out = StringBuilder(v.length)
        var i = 0
        while (i < v.length) {
            val ch = v[i]
            if (ch == '\\' && i + 1 < v.length) {
                val next = v[i + 1]
                out.append(if (next == 'n' || next == 'N') '\n' else next)
                i += 2
            } else {
                out.append(ch)
                i++
            }
        }
        return out.toString()
    }

    fun escape(text: String): String = text
        .replace("\\", "\\\\").replace(";", "\\;").replace(",", "\\,")
        .replace("\r\n", "\n").replace("\r", "\n").replace("\n", "\\n")

    /** Parts joined with ';', each escaped — the inverse of [VProperty.components]. */
    fun joinComponents(parts: List<String?>): String = parts.joinToString(";") { escape(it ?: "") }
}
