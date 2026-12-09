package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Test

class FocusDialTest {
    private fun angleOf(m: Int) = (FocusDial.VALUES.indexOf(m) + 1) * 360f / FocusDial.VALUES.size

    @Test fun `the steps grow with the time, up to a day`() {
        assertEquals(5, FocusDial.VALUES.first())
        assertEquals(24 * 60, FocusDial.VALUES.last())
        for (m in listOf(5, 45, 60, 120, 135, 240, 270, 480, 540, 720, 1440)) assertEquals(m, FocusDial.minutesAt(angleOf(m), m))
        assertEquals(FocusDial.VALUES.size, FocusDial.VALUES.distinct().size)
        assertEquals(FocusDial.VALUES.toList(), FocusDial.VALUES.sorted())
        assertEquals(120, FocusDial.snap(118))
        assertEquals(1440, FocusDial.snap(5000))
        assertEquals(135, FocusDial.step(120, 1))
        assertEquals(1440, FocusDial.step(1440, 1))
        assertEquals(5, FocusDial.step(5, -1))
    }

    @Test fun `it holds at the ends instead of jumping across the top`() {
        assertEquals(1440, FocusDial.minutesAt(4f, 1380)) // past full: stays full
        assertEquals(5, FocusDial.minutesAt(356f, 10))    // back past zero: stays at the least
    }

    @Test fun `labels read naturally`() {
        assertEquals("45 min", FocusDial.label(45))
        assertEquals("1 h", FocusDial.label(60))
        assertEquals("1 h 30 min", FocusDial.label(90))
        assertEquals("1:05", FocusDial.big(65))
        assertEquals("24:00", FocusDial.big(1440))
        assertEquals("24 h", FocusDial.label(1440))
        assertEquals("30", FocusDial.big(30))
    }

    @Test fun `saved lengths are kept sane`() {
        assertEquals(45, FocusTimes.clean(47, 30))
        assertEquals(600, FocusTimes.clean(610, 30))
        assertEquals(1440, FocusTimes.clean(1440, 30))
        assertEquals(30, FocusTimes.clean(1441, 30))
        assertEquals(30, FocusTimes.clean(9999, 30))
        assertEquals(60, FocusTimes.clean(0, 60))
        assertEquals("90 min", FocusTimes.short(90))
        assertEquals("2 h", FocusTimes.short(120))
        assertEquals("2.5 h", FocusTimes.short(150))
        assertEquals("25 min", FocusTimes.short(25))
    }
}
