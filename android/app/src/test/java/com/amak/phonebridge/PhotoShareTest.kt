package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PhotoShareTest {
    /** The laptop shows "Getting it…" until a file with the number it gave arrives or stops. */
    @Test fun a_picture_that_cannot_be_sent_is_answered_at_once() {
        val (start, stop) = notComing("abc123def456").also { assertEquals(2, it.size) }
        assertEquals("file_start", start.getString("t"))
        assertEquals("abc123def456", start.getString("req"))
        assertEquals("file_cancel", stop.getString("t"))
        assertEquals(start.getString("id"), stop.getString("id"))
        assertTrue(start.getString("id").length in 1..40) // a longer one the laptop ignores
        assertTrue(notComing("x".repeat(90)).all { it.getString("id").length <= 40 })
    }

    @Test fun a_picture_taken_with_the_phone_upright_is_turned_upright() {
        assertEquals(90, turnFor(6))
        assertEquals(180, turnFor(3))
        assertEquals(270, turnFor(8))
        assertEquals(0, turnFor(1))
        assertEquals(0, turnFor(0)) // the picture doesn't say
    }

    /** Before Android 10. A small one stays sharp, and thirty big ones still fit in the one message they travel in. */
    @Test fun previews_are_about_as_big_whatever_the_size_of_the_picture() {
        for ((w, h) in listOf(640 to 480, 1080 to 2160, 1600 to 1200, 4000 to 3000, 8000 to 6000)) {
            val long = maxOf(w, h) / shrink(w, h, 320)
            assertTrue("$w x $h gives $long", long in 320..639)
        }
        assertEquals(1, shrink(300, 200, 320)) // small already
        assertEquals(1, shrink(-1, -1, 320)) // not a picture
    }

    @Test fun pictures_of_the_same_second_are_all_new() {
        assertTrue(later(100, 8, 100, 7))
        assertFalse(later(100, 7, 100, 7)) // the same one
        assertFalse(later(100, 6, 100, 7))
        assertTrue(later(101, 3, 100, 7))
        assertFalse(later(99, 9, 100, 7))
    }
}
