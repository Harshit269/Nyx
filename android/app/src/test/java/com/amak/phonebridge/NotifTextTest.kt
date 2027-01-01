package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Test

class NotifTextTest {
    @Test fun `every message of a chat, with who sent it in a group`() {
        val m = listOf("Ruchit" to "did u finish", "Sam" to "  no ", "Ruchit" to "xd", "x" to " ")
        assertEquals("Ruchit: did u finish\nSam: no\nRuchit: xd", NotifText.chat(m, group = true))
        assertEquals("did u finish\nno\nxd", NotifText.chat(m, group = false))
    }

    @Test fun `only the newest dozen`() {
        val m = (1..30).map { "a" to "m$it" }
        val t = NotifText.chat(m, false).lines()
        assertEquals(12, t.size); assertEquals("m19", t[0]); assertEquals("m30", t.last())
        assertEquals("", NotifText.chat(emptyList(), true))
    }

    @Test fun `silent is low or min, never unknown or loud`() {
        assertEquals(listOf(false, false, true, true, false, false), listOf(-1000, 0, 1, 2, 3, 4).map { NotifText.silent(it) })
    }

    @Test fun `an inbox's lines`() = assertEquals("a\nb", NotifText.lines(listOf(" a", "", "b ")))
}
