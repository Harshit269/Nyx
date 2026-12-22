package com.amak.phonebridge

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class LinkQuietTest {
    @Test fun a_laptop_that_pinged_recently_is_kept() {
        assertFalse(Link.stale(heardAt = 1_000_000, now = 1_000_000 + 30_000))
        assertFalse(Link.stale(heardAt = 1_000_000, now = 1_000_000 + Link.QUIET_MS))
    }

    @Test fun a_laptop_quiet_past_two_missed_pings_and_the_read_timeout_is_dropped() {
        assertTrue(Link.stale(heardAt = 1_000_000, now = 1_000_000 + Link.QUIET_MS + 1))
        // asleep for hours: the clock kept counting
        assertTrue(Link.stale(heardAt = 1_000_000, now = 1_000_000 + 3 * 60 * 60 * 1000L))
    }
}
