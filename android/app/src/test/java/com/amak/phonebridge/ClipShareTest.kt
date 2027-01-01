package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipShareTest {
    @Test fun theSameTextCopiedAgainLaterIsNewButAnEchoIsnt() {
        assertTrue(ClipShare.isEcho("a", "a", since = 300, copied = true))      // the laptop's text, just put on this clipboard
        assertFalse(ClipShare.isEcho("a", "a", since = 5_000, copied = true))   // the laptop may hold something else by now
        assertFalse(ClipShare.isEcho("new", "old", since = 0, copied = true))
    }

    @Test fun textThatIsTooLongIsNotCalledNoText() {
        assertEquals(ClipShare.Result.TOO_LONG, ClipShare.send("x".repeat(5_000_000), onlyIfNew = false))
        assertEquals(ClipShare.Result.NOTHING, ClipShare.send("  ", onlyIfNew = false))
        assertEquals(ClipShare.Result.NOTHING, ClipShare.send(null, onlyIfNew = false))
    }

    @Test fun openingNyxNeverSendsWhatTheLaptopHadBefore() {
        assertTrue(ClipShare.isEcho("a", "a", since = 86_400_000, copied = false))
        assertFalse(ClipShare.isEcho("new", "old", since = 86_400_000, copied = false))
    }
}
