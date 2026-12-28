package org.hyperstarit.twentyfourseven

import java.io.File
import java.util.Locale
import javax.xml.parsers.DocumentBuilderFactory
import org.hyperstarit.twentyfourseven.ui.settings.AppLanguage
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.w3c.dom.Element

/** Checks every `values-<language>/strings.xml` against the English original. */
class TranslationsTest {
    /** Languages with every text translated; one still in work isn't listed, its missing texts show in English. */
    private val complete = setOf("de")

    private val res = File("src/main/res")
    private val placeholder = Regex("""%\d+\$[\d.]*[a-z]""")

    /** name → its placeholders (of a plural: of its "other" form). */
    private fun texts(folder: String): Map<String, List<String>> {
        val root = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(File(res, "$folder/strings.xml")).documentElement
        return (0 until root.childNodes.length).mapNotNull { root.childNodes.item(it) as? Element }
            .filter { it.getAttribute("translatable") != "false" }
            .associate { e ->
                val items = e.getElementsByTagName("item")
                val text = (0 until items.length).map { items.item(it) as Element }.firstOrNull { it.getAttribute("quantity") == "other" } ?: e
                e.getAttribute("name") to placeholder.findAll(text.textContent).map { it.value }.toList().sorted()
            }
    }

    @Test
    fun `translations have the original's texts and placeholders`() {
        val english = texts("values")
        val folders = res.list()!!.filter { it.startsWith("values-") && File(res, "$it/strings.xml").exists() }
        assertTrue(folders.containsAll(complete.map { "values-$it" }))
        for (folder in folders) {
            val translated = texts(folder)
            assertEquals("$folder: unknown texts", emptySet<String>(), translated.keys - english.keys)
            for ((name, used) in translated) assertEquals("$folder: placeholders of $name", english[name], used)
            if (folder.removePrefix("values-") in complete) assertEquals("$folder: missing texts", emptySet<String>(), english.keys - translated.keys)
        }
    }

    @Test
    fun `a picked language keeps the phone's region`() {
        assertEquals("en-AT", AppLanguage.inRegion(Locale.ENGLISH, "AT").toLanguageTag())
        assertEquals("pt-BR", AppLanguage.inRegion(Locale.forLanguageTag("pt-BR"), "AT").toLanguageTag())
        assertEquals("en", AppLanguage.inRegion(Locale.ENGLISH, "").toLanguageTag())
        assertEquals("Deutsch", AppLanguage.nameOf(Locale.GERMAN))
    }
}
