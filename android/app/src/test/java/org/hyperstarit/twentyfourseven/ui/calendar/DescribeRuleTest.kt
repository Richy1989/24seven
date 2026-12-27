package org.hyperstarit.twentyfourseven.ui.calendar

import org.junit.Assert.assertEquals
import org.junit.Test

class DescribeRuleTest {
    @Test
    fun `which weekday of the month is said in words`() {
        assertEquals("Every month on the last Tue", describeRule("FREQ=MONTHLY;BYDAY=-1TU"))
        assertEquals("Every month on the first Mon, the third Mon", describeRule("FREQ=MONTHLY;BYDAY=1MO,3MO"))
        assertEquals("Every month on the last Tue", describeRule("FREQ=MONTHLY;BYDAY=TU;BYSETPOS=-1"))
        assertEquals("Every month on the first of Mon, Tue", describeRule("FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=1"))
        assertEquals("Every 2 weeks on Mon, Fri, 4 times", describeRule("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;COUNT=4"))
    }
}
