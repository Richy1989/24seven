package org.hyperstarit.twentyfourseven.ui.calendar

import java.time.LocalDate
import java.time.YearMonth
import org.hyperstarit.twentyfourseven.calendar.DateRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

class LoadedWindowTest {
    private val start = LoadedWindow.around(LocalDate.of(2027, 1, 14), agenda = false, loaded = null)

    @Test
    fun `loads three months on either side`() {
        assertEquals(DateRange(LocalDate.of(2026, 10, 1), LocalDate.of(2027, 5, 1)), start.range)
    }

    @Test
    fun `stays put while the screen is near the middle`() {
        assertSame(start, LoadedWindow.around(LocalDate.of(2027, 2, 28), false, start))
        assertSame(start, LoadedWindow.around(LocalDate.of(2026, 12, 1), false, start))
        assertEquals(YearMonth.of(2027, 3), LoadedWindow.around(LocalDate.of(2027, 3, 1), false, start).middle)
    }

    @Test
    fun `swiping month after month always finds the next page loaded`() {
        for (direction in listOf(1L, -1L)) {
            var loaded = start
            var month = YearMonth.of(2027, 1)
            repeat(30) {
                month = month.plusMonths(direction)
                // What was loaded before this page came up already holds it, spilled-over weeks included.
                assertTrue(loaded.range.from <= month.atDay(1).minusDays(6))
                assertTrue(loaded.range.to > month.atEndOfMonth().plusDays(13))
                loaded = LoadedWindow.around(month.atDay(1), false, loaded)
            }
        }
    }

    @Test
    fun `the agenda has its own window`() {
        val agenda = LoadedWindow.around(LocalDate.of(2027, 1, 14), true, start)
        assertEquals(DateRange(LocalDate.of(2026, 12, 1), LocalDate.of(2027, 8, 1)), agenda.range)
        assertEquals(start, LoadedWindow.around(LocalDate.of(2027, 1, 14), false, agenda))
    }
}
