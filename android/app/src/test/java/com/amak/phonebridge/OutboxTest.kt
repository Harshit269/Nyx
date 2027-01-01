package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.InputStream

class OutboxTest {
    private var link: String? = "wifi"
    private var onWire: (JSONObject) -> Unit = {}
    private val sent = mutableListOf<String>()
    private val told = mutableListOf<String>()
    private val box = Outbox<String>({ link }, { m, l -> onWire(m); (l == link).also { if (it) sent += m.getString("t") } }) { f, ok, msg ->
        told += f.name + (if (ok) " sent: " else " failed: ") + msg
    }

    private fun file(name: String, size: Int = 10, input: InputStream = ByteArray(size).inputStream()) = FileShare.Outgoing(name, size.toLong(), input)
    private fun send(vararg f: FileShare.Outgoing) = box.send(object : android.content.ContextWrapper(null) {}, f.toList(), "laptop")

    @Test fun `each file is told about by its own name`() {
        val a = file("a.txt")
        val b = file("b.txt", input = object : InputStream() { override fun read(): Int = throw java.io.IOException("gone") })
        val c = file("c.txt")
        send(a, b, c)
        assertEquals(listOf("b.txt failed: Couldn't read that file."), told)
        box.ended(c.id, false, "The laptop is out of disk space.")
        box.ended(a.id, true, "Saved.")
        assertEquals(listOf("c.txt failed: The laptop is out of disk space.", "a.txt sent: Saved."), told.drop(1))
    }

    @Test fun `two files with one name are still two files`() {
        val a = file("IMG_1.jpg")
        val b = file("IMG_1.jpg")
        send(a, b)
        box.ended(b.id, true, "Saved.")
        box.ended(b.id, true, "Saved.")
        assertEquals(1, told.size)
        box.linkEnded("wifi")
        assertEquals(2, told.size)
    }

    @Test fun `a link that drops halfway fails that file and the ones after it`() {
        val a = file("a.txt")
        val b = file("b.txt")
        onWire = { if (it.getString("t") == "file_part" && it.getString("id") == b.id) link = null }
        send(a, b, file("c.txt"))
        assertEquals(listOf("b.txt failed: The link dropped while sending.", "c.txt failed: The laptop isn't linked."), told)
    }

    @Test fun `a file nobody answered for is told about when its own link ends, once`() {
        val a = file("a.txt")
        send(a)
        link = "usb" // the laptop moved over to the cable
        send(file("b.txt"))
        assertEquals(emptyList<String>(), told)
        box.linkEnded("wifi")
        assertEquals(listOf("a.txt failed: The link dropped before the laptop said it arrived."), told)
        box.linkEnded("wifi")
        box.ended(a.id, true, "Saved.")
        assertEquals(1, told.size)
        box.linkEnded("usb")
        assertEquals("b.txt failed: The link dropped before the laptop said it arrived.", told.last())
    }

    @Test fun `a file the laptop refuses isn't sent to its end`() {
        val film = file("film.mp4", size = 20 * FileShare.CHUNK)
        onWire = { if (it.optInt("seq") == 1) box.ended(film.id, false, "The laptop is out of disk space.") }
        send(film)
        assertEquals(listOf("film.mp4 failed: The laptop is out of disk space."), told)
        assertEquals(listOf("file_start", "file_part"), sent.distinct())
        assertTrue("stopped soon after: $sent", sent.size <= 4)
    }
}
