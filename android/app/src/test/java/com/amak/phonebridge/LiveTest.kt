package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Test

class LiveTest {
    @Test fun percent_is_clamped_and_unknown_sizes_read_as_zero() {
        assertEquals(42, Live.Transfer.percent(42, 100))
        assertEquals(100, Live.Transfer.percent(150, 100))
        assertEquals(0, Live.Transfer.percent(5, 0))
        assertEquals(0, Live.Transfer.percent(5, -1))
        assertEquals(50, Live.Transfer.percent(2L shl 30, 4L shl 30)) // no overflow past 2 GB
    }

    @Test fun amounts_read_naturally() {
        assertEquals("1.0 MB of 4.0 MB", Live.Transfer.amount(1L shl 20, 4L shl 20))
        assertEquals("2 KB", Live.Transfer.amount(1500, -1))
        assertEquals("1.5 GB of 3.0 GB", Live.Transfer.amount(3L shl 29, 3L shl 30))
    }

    @Test fun the_timer_reads_as_the_laptop_writes_it() {
        assertEquals("25:00", Live.Clock.of(1500))
        assertEquals("0:05", Live.Clock.of(5))
        assertEquals("1:05:00", Live.Clock.of(3900))
    }

    @Test fun dots_sit_inside_the_bar() {
        val p = Live.Segments.points()
        assertEquals(9, p.size)
        assert(p.all { it in 1..99 })
    }
}
