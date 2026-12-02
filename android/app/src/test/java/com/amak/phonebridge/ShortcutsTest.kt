package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Test

class ShortcutsTest {
    private val all = listOf("a", "b", "c", "d", "e", "f", "g", "h", "i")

    @Test fun `first four until you choose`() = assertEquals(listOf("a", "b", "c", "d"), Shortcuts.parse(null, all))
    @Test fun `none is a choice too`() = assertEquals(emptyList<String>(), Shortcuts.parse("", all))
    @Test fun `unknown and repeated ones are dropped`() = assertEquals(listOf("c", "a"), Shortcuts.parse("c,zzz,a,c", all))
    @Test fun `never more than eight`() {
        assertEquals(8, Shortcuts.parse(all.joinToString(","), all).size)
        assertEquals(all.take(8), Shortcuts.add(all.take(8), "i"))
    }
    @Test fun `adding twice changes nothing`() = assertEquals(listOf("a"), Shortcuts.add(listOf("a"), "a"))
    @Test fun `moving stops at the ends`() {
        assertEquals(listOf("b", "a", "c"), Shortcuts.move(listOf("a", "b", "c"), "b", -1))
        assertEquals(listOf("a", "b"), Shortcuts.move(listOf("a", "b"), "a", -1))
        assertEquals(listOf("a", "b"), Shortcuts.move(listOf("a", "b"), "b", 1))
        assertEquals(listOf("a", "b"), Shortcuts.move(listOf("a", "b"), "x", 1))
    }
}
