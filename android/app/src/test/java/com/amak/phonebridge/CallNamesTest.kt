package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CallNamesTest {
    private fun onACallWith(number: String) = CallNames().apply { ringing(number, 1); talking(number) }

    @Test fun one_call_is_whoever_android_says() {
        val n = CallNames()
        n.ringing("111", 1); assertEquals("111", n.now)
        n.talking("111"); assertEquals("111", n.now); assertNull(n.since)
        n.over(); assertEquals("", n.now)
        // one you made: Android's first copy of the news has no number
        n.talking(""); assertEquals("", n.now)
        n.talking("222"); assertEquals("222", n.now)
        n.talking(""); assertEquals("222", n.now)
    }

    @Test fun a_second_caller_you_turn_down_leaves_the_first() {
        val n = onACallWith("111")
        n.ringing("222", 50); assertEquals("222", n.now); assertEquals(50L, n.since)
        n.talking("222"); assertEquals("", n.now) // nobody can tell yet
        assertTrue(n.log(listOf("222"))); assertEquals("111", n.now)
        assertNull(n.since) // nothing left to ask
        assertFalse(n.log(listOf("222")))
    }

    @Test fun a_second_caller_you_pick_up_is_shown_until_that_call_is_over() {
        val n = onACallWith("111")
        n.ringing("222", 50); n.talking("222")
        assertTrue(n.log(emptyList())); assertEquals("222", n.now)
        assertFalse(n.log(emptyList()))
        assertTrue(n.log(listOf("222"))); assertEquals("111", n.now)
    }

    @Test fun when_the_first_one_hangs_up_the_second_stays() {
        val n = onACallWith("111")
        n.ringing("222", 50); n.talking("222"); n.log(emptyList())
        assertFalse(n.log(listOf("111"))); assertEquals("222", n.now)
    }

    @Test fun the_log_says_nothing_about_one_that_still_rings() {
        val n = onACallWith("111")
        n.ringing("222", 50)
        assertFalse(n.log(emptyList())); assertEquals("222", n.now)
    }

    @Test fun a_second_one_dialled_here() {
        assertFalse(CallNames().dialled("222", 1)) // the first call: Android says it itself
        val n = onACallWith("111")
        assertTrue(n.dialled("22 2-2", 50)); assertEquals("22 2-2", n.now)
        assertTrue(n.log(listOf("2222"))); assertEquals("111", n.now)
    }

    @Test fun a_third_caller_turned_down_leaves_the_second() {
        val n = onACallWith("111")
        n.ringing("222", 50); n.talking("222"); n.log(emptyList())
        n.ringing("333", 90); assertEquals("333", n.now)
        n.talking("333"); assertTrue(n.log(listOf("333"))); assertEquals("222", n.now)
    }

    @Test fun without_the_call_log_it_names_nobody() {
        val n = CallNames()
        n.ringing("", 1); n.talking("")
        n.ringing("", 50); n.talking("")
        assertEquals("", n.now)
    }

    /** Nyx was started in the middle of a call, so it doesn't know with whom: never name the second caller instead. */
    @Test fun started_in_the_middle_of_a_call() {
        val c = CallNames()
        c.talking("")
        assertTrue(c.inCall)
        assertEquals("", c.now)
        c.ringing("222", 1000)
        assertEquals("222", c.now)
        c.talking("222") // turned down: Android says "talking" with the newest number
        assertEquals("", c.now)
        c.log(listOf("222"))
        assertEquals("", c.now)
        assertNull(c.since)
    }
}
