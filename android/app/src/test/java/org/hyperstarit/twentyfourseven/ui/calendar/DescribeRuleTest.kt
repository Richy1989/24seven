package org.hyperstarit.twentyfourseven.ui.calendar

import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class DescribeRuleTest {
    @Test
    fun `which weekday of the month is said in words`() {
        assertEquals("Every month on the last Tue", describeRule("FREQ=MONTHLY;BYDAY=-1TU"))
        assertEquals("Every month on the first Mon, the third Mon", describeRule("FREQ=MONTHLY;BYDAY=1MO,3MO"))
        assertEquals("Every month on the last Tue", describeRule("FREQ=MONTHLY;BYDAY=TU;BYSETPOS=-1"))
        assertEquals("Every month on the first of Mon, Tue", describeRule("FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=1"))
        assertEquals("Every 2 weeks on Mon, Fri, 4 times", describeRule("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;COUNT=4"))
    }

    @Test
    @Config(qualifiers = "de-rAT")
    fun `rules and reminders are German sentences`() {
        assertEquals("Jeden Monat am letzten Di", describeRule("FREQ=MONTHLY;BYDAY=-1TU"))
        assertEquals("Jeden Monat am ersten von Mo, Di", describeRule("FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=1"))
        assertEquals("Alle 2 Wochen am Mo, Fr, 4 Mal", describeRule("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;COUNT=4"))
        assertEquals("Jeden Tag, bis 31.12.2026", describeRule("FREQ=DAILY;UNTIL=20261231"))
        assertEquals("1 Tag vorher", reminderText(1440, allDay = false))
        assertEquals("15 Minuten vorher", reminderText(15, allDay = false))
    }
}
