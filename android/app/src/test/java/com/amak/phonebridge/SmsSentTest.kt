package com.amak.phonebridge

import org.junit.Assert.*
import org.junit.Test

class SmsSentTest {
    @Test fun `a long text is sent only once every part is`() {
        SmsSent.add("a", "123", 3)
        assertNull(SmsSent.report("a", -1))
        assertNull(SmsSent.report("a", -1))
        assertEquals(-1, SmsSent.report("a", -1)!!.error)
        assertNull("a report after the last", SmsSent.report("a", -1))
    }

    @Test fun `one part failing fails the text, with its reason`() {
        SmsSent.add("b", "123", 2)
        assertNull(SmsSent.report("b", 4))
        assertEquals(4, SmsSent.report("b", -1)!!.error)
        assertTrue(SmsSent.why(4).contains("signal"))
        assertTrue(SmsSent.why(2).contains("airplane"))
    }

    @Test fun `an unknown report is ignored`() = assertNull(SmsSent.report("nope", -1))
}
