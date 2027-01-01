package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class FileShareTest {
    @Test fun keepsOrdinaryNames() {
        assertEquals("Holiday photo.jpg", FileShare.safeName("Holiday photo.jpg"))
    }

    @Test fun dropsFoldersAndTraversal() {
        assertEquals("passwd", FileShare.safeName("../../etc/passwd"))
        assertEquals("evil.exe", FileShare.safeName("C:\\Windows\\System32\\evil.exe"))
        assertEquals("file", FileShare.safeName(".."))
        assertEquals("file", FileShare.safeName(""))
    }

    @Test fun removesReservedAndControlCharacters() {
        val n = FileShare.safeName("a<b>c:d\"e|f?g*h\u0000i\n.txt")
        assertEquals("abcdefghi.txt", n)
    }

    @Test fun dropsHiddenMarksAsTheLaptopDoes() {
        assertEquals("photoexe.jpg", FileShare.safeName("photo\u202Eexe.jpg"))
        assertEquals("ab.png", FileShare.safeName("a\u200Db\u0085.png"))
    }

    @Test fun trimsTrailingDotsAndSpaces() {
        assertEquals("notes", FileShare.safeName("notes. . "))
    }

    @Test fun shortensLongNamesButKeepsTheExtension() {
        val n = FileShare.safeName("x".repeat(300) + ".pdf")
        assertTrue(n.length <= 120)
        assertTrue(n.endsWith(".pdf"))
        assertFalse(n.contains('/'))
    }

    /** Sends a small file over a link that's gone from the message [dropAt] on; what send() makes of it. */
    private fun send(dropAt: String?): String? {
        var up = true
        val f = FileShare.Outgoing("a.txt", 10, ByteArray(10).inputStream())
        return FileShare.send(object : android.content.ContextWrapper(null) {}, f, "laptop") { m ->
            if (m.getString("t") == dropAt) up = false
            up
        }
    }

    @Test fun aLinkThatDropsWhileSendingIsNoticedAlsoAtTheVeryEnd() {
        assertNull(send(dropAt = null))
        assertEquals("The laptop isn't linked.", send(dropAt = "file_start"))
        assertEquals("The link dropped while sending.", send(dropAt = "file_part"))
        assertEquals("The link dropped while sending.", send(dropAt = "file_end"))
    }
}
