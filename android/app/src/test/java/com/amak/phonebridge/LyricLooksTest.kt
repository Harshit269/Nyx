package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class LyricLooksTest {
    private fun line(text: String, start: Int, end: Int, vararg words: Pair<Int, Int>) = SongLyrics.Line(text, start, end, words.toList())

    @Test
    fun wordTimesAreKept() {
        val w = LyricLooks.words(line("one two three", 1000, 4000, 1000 to 4, 1400 to 4, 2100 to 5))
        assertEquals(listOf("one" to 1000, "two" to 1400, "three" to 2100), w)
    }

    @Test
    fun lineTimedWordsAreSpreadInOrder() {
        val w = LyricLooks.words(line("a b c d", 2000, 6000))
        assertEquals(4, w.size)
        assertEquals(2000, w[0].second)
        assertTrue(w.zipWithNext().all { it.second.second > it.first.second })
        assertTrue(w.last().second < 6000)
    }

    @Test
    fun longGapsShowNothing() {
        val l = SongLyrics(listOf(line("first", 1000, 3000), line("second", 20000, 22000), line("third", 22500, 24000)), true)
        assertEquals(-1, LyricLooks.showing(l, 500))
        assertEquals(0, LyricLooks.showing(l, 2000))
        assertEquals(0, LyricLooks.showing(l, 3500))
        assertEquals(-1, LyricLooks.showing(l, 10000))
        assertEquals(1, LyricLooks.showing(l, 22200))
        assertEquals(-1, LyricLooks.showing(l, 30000))
    }
}
