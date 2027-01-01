package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import kotlin.concurrent.thread

class CallWireTest {
    private val secret = LinkCipher.unb64("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=")

    // ---------------------------------------------------------------- who is who

    /** What Nyx says to whoever comes to a door, before it knows who that is. */
    private fun hello(n: ByteArray) = (JSONObject().put("t", "nyx_hello").put("phone", "p").put("n", LinkCipher.b64(n)).toString() + "\n").toByteArray()

    private enum class Whom { NYX, STRANGER, GO }
    private fun whom(m: HelperTalk.Met) = if (m.go) Whom.GO else if (m.line != null) Whom.NYX else Whom.STRANGER

    /** The helper at Nyx's inner door: what each side made of the other. */
    private fun meet(helperKey: ByteArray, nyxKey: ByteArray?, version: Int = HelperTalk.VERSION): Pair<Whom, Boolean> {
        ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { door ->
            var let = false
            val nyx = thread {
                door.accept().use { s ->
                    val n = LinkCipher.random(16)
                    s.getOutputStream().write(hello(n))
                    val said = JSONObject(LineIn(s.getInputStream()).readLine()!!)
                    val answer = HelperTalk.answer(said, nyxKey, n)
                    let = answer != null
                    s.getOutputStream().write(((answer ?: HelperTalk.NO) + "\n").toByteArray())
                }
            }
            val met = Socket(InetAddress.getLoopbackAddress(), door.localPort).use {
                it.soTimeout = 5000
                whom(HelperTalk.knock(it.getInputStream(), it.getOutputStream(), "laptop", helperKey, version))
            }
            nyx.join(5000)
            return met to let
        }
    }

    @Test fun both_prove_the_same_key_before_anything_else() {
        val key = HelperTalk.key(secret)
        assertEquals(Whom.NYX to true, meet(key, key))
    }

    @Test fun a_helper_with_the_wrong_key_is_sent_home_for_good() {
        assertEquals(Whom.GO to false, meet(ByteArray(32), HelperTalk.key(secret)))
    }

    @Test fun so_is_one_whose_laptop_was_forgotten_or_that_is_too_old() {
        val key = HelperTalk.key(secret)
        assertEquals(Whom.GO to false, meet(key, null))
        assertEquals(Whom.GO to false, meet(key, key, version = HelperTalk.VERSION - 1))
    }

    /** While Nyx isn't running, any app can sit at that door. It mustn't get to hear a call. */
    @Test fun an_app_in_nyxs_place_is_not_believed() {
        ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { door ->
            val other = thread {
                door.accept().use { s ->
                    s.getOutputStream().write(hello(ByteArray(16)))
                    LineIn(s.getInputStream()).readLine()
                    s.getOutputStream().write("{\"t\":\"nyx_helper_ok\",\"mac\":\"${LinkCipher.b64(ByteArray(32))}\"}\n".toByteArray())
                }
            }
            val met = Socket(InetAddress.getLoopbackAddress(), door.localPort).use {
                whom(HelperTalk.knock(it.getInputStream(), it.getOutputStream(), "laptop", HelperTalk.key(secret)))
            }
            other.join(5000)
            assertEquals(Whom.STRANGER, met)
        }
    }

    /** The laptop makes the same key (the same answer stands in its tests). */
    @Test fun the_helpers_key_is_its_own_and_the_same_on_both_sides() {
        assertEquals("KdUgpJrl71tfaCks6rmXkUFnyKHf+aEEsgVXzfGXD/I=", LinkCipher.b64(HelperTalk.key(secret)))
        assertFalse(HelperTalk.key(secret).contentEquals(secret))
    }

    // -------------------------------------------------------- what they say to each other

    /** Both ends of a way between Nyx and its helper, with what goes along it. */
    private class Way(key: ByteArray, nPhone: ByteArray = ByteArray(16), n: ByteArray = ByteArray(16) { 1 }, input: ByteArray = ByteArray(0)) {
        val sent = ByteArrayOutputStream()
        val nyx = HelperTalk.nyxLine(ByteArrayInputStream(input), sent, key, nPhone, n)
        val helper by lazy { nyx.flush(); HelperTalk.helperLine(ByteArrayInputStream(sent.toByteArray()), ByteArrayOutputStream(), key, nPhone, n) }
    }

    @Test fun pieces_arrive_as_they_were_sent() {
        val w = Way(HelperTalk.key(secret))
        val sound = ByteArray(Pcm.FRAME) { (it * 7).toByte() }
        w.nyx.write(HelperTalk.START, byteArrayOf(2))
        w.nyx.write(HelperTalk.SOUND, sound)
        w.nyx.write(HelperTalk.STOP)
        w.helper.read()!!.let { assertEquals(HelperTalk.START, it.what); assertArrayEquals(byteArrayOf(2), it.data) }
        w.helper.read()!!.let { assertEquals(HelperTalk.SOUND, it.what); assertArrayEquals(sound, it.data) }
        w.helper.read()!!.let { assertEquals(HelperTalk.STOP, it.what); assertEquals(0, it.data.size) }
        assertNull(w.helper.read())
    }

    /** The helper's screen pictures come the same way, and are far bigger than sound. */
    @Test fun a_whole_picture_gets_through_and_an_endless_one_does_not() {
        val key = HelperTalk.key(secret)
        fun from(size: Int): HelperTalk.Piece? {
            val out = ByteArrayOutputStream()
            HelperTalk.helperLine(ByteArrayInputStream(ByteArray(0)), out, key, ByteArray(16), ByteArray(16)).also { it.write(HelperTalk.SCREEN, ByteArray(size) { i -> i.toByte() }); it.flush() }
            return HelperTalk.nyxLine(ByteArrayInputStream(out.toByteArray()), ByteArrayOutputStream(), key, ByteArray(16), ByteArray(16)).read()
        }
        from(3_000_000)!!.let { assertEquals(HelperTalk.SCREEN, it.what); assertEquals(3_000_000, it.data.size); assertEquals(200.toByte(), it.data[200]) }
        assertNull(from(9_000_000))
    }

    /** The helper opens a way of its own for the screen, and says so while it proves itself. */
    @Test fun a_way_for_the_screen_is_announced() {
        val said = ByteArrayOutputStream()
        val n = ByteArray(16) { 3 }
        HelperTalk.knock(ByteArrayInputStream(hello(n)), said, "laptop", HelperTalk.key(secret), part = "screen 7")
        val o = JSONObject(said.toString().trim())
        assertEquals("screen 7", o.getString("part"))
        assertNotNull(HelperTalk.answer(o, HelperTalk.key(secret), n))
        assertNull(HelperTalk.answer(o, HelperTalk.key(ByteArray(32)), n))
    }

    /**
     * An app that took the door while Nyx was away can pass the proofs on between the two, and both believe them. It
     * must gain nothing: it can't read what they say then, nor say anything itself.
     */
    @Test fun an_app_in_the_middle_hears_nothing_and_says_nothing() {
        val w = Way(HelperTalk.key(secret))
        val sound = ByteArray(Pcm.FRAME) { 0x55 }
        w.nyx.write(HelperTalk.SOUND, sound)
        w.nyx.flush()
        val seen = w.sent.toByteArray()
        assertFalse(seen.toList().windowed(8).any { piece -> piece.all { it == 0x55.toByte() } })
        // its own word, one of another meeting, one in the wrong direction: none is taken
        val key = HelperTalk.key(secret)
        fun taken(bytes: ByteArray) = HelperTalk.helperLine(ByteArrayInputStream(bytes), ByteArrayOutputStream(), key, ByteArray(16), ByteArray(16) { 1 }).read()
        assertNotNull(taken(seen))
        assertNull(taken(byteArrayOf(0, 0, 0, 2, 0, 1)))
        assertNull(taken(SealedOut(ByteArray(32)).seal(byteArrayOf(HelperTalk.START.toByte(), 0, 1))))
        assertNull(taken(Way(key, nPhone = ByteArray(16) { 9 }).let { it.nyx.write(HelperTalk.START); it.nyx.flush(); it.sent.toByteArray() }))
        assertNull(Way(key, input = seen).nyx.read())
    }

    /** A call ends on the window's thread: that one can't wait, and Android ends an app that writes to a socket from there. */
    @Test fun whoever_says_something_to_the_helper_does_not_wait_for_it() {
        ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { door ->
            val s = Socket(InetAddress.getLoopbackAddress(), door.localPort)
            val key = HelperTalk.key(secret)
            val h = CallWire.Helper(s, HelperTalk.nyxLine(s.getInputStream(), s.getOutputStream(), key, ByteArray(16), ByteArray(16)), "laptop")
            door.accept().use { stuck -> // it takes nothing for now
                val said = thread { repeat(5000) { h.send(HelperTalk.SOUND, ByteArray(Pcm.FRAME)) }; assertTrue(h.send(HelperTalk.STOP)) }
                said.join(5000)
                assertFalse(said.isAlive)
                // then it does: some sound is left out, but not what it has to know
                val there = HelperTalk.helperLine(stuck.getInputStream(), stuck.getOutputStream(), key, ByteArray(16), ByteArray(16))
                val got = generateSequence { there.read() }.takeWhile { it.what != HelperTalk.STOP }.toList()
                assertTrue(got.size in 1..4999 && got.all { it.what == HelperTalk.SOUND && it.data.size == Pcm.FRAME })
                h.close()
                assertFalse(h.send(HelperTalk.STOP))
            }
        }
    }

    @Test fun one_that_breaks_off_halfway_is_an_end_not_a_piece() {
        val w = Way(HelperTalk.key(secret))
        w.nyx.write(HelperTalk.SOUND, ByteArray(100))
        w.nyx.flush()
        val half = w.sent.toByteArray().copyOf(60)
        assertNull(HelperTalk.helperLine(ByteArrayInputStream(half), ByteArrayOutputStream(), HelperTalk.key(secret), ByteArray(16), ByteArray(16) { 1 }).read())
    }

    @Test fun sound_is_sealed_as_the_laptop_expects_it() {
        // the laptop's own Seal makes the same bytes of these (the same answer stands in its tests)
        val key = ByteArray(32) { it.toByte() }
        val packet = SealedOut(key).seal(byteArrayOf(1, 2, 3, 4))
        assertEquals("AAAAIAAAAAAAAAAAAAAAARTUvPgWA7A1oflNzVdE5QXhnesN", LinkCipher.b64(packet))
    }

    private fun opened(key: ByteArray, bytes: ByteArray) = SealedIn(key, DataInputStream(ByteArrayInputStream(bytes)))

    @Test fun what_was_changed_or_sent_twice_on_the_way_is_not_let_in() {
        val key = LinkCipher.random(32)
        val out = SealedOut(key)
        val one = out.seal(ByteArray(40) { 5 })
        val two = out.seal(ByteArray(40) { 6 })
        opened(key, one + two).let { assertEquals(5, it.next()!![0].toInt()); assertEquals(6, it.next()!![0].toInt()); assertNull(it.next()) }
        opened(key, one + one).let { assertNotNull(it.next()); assertNull(it.next()) }
        opened(key, two + one).let { assertNotNull(it.next()); assertNull(it.next()) }
        assertNull(opened(key, one.copyOf().also { it[30] = (it[30].toInt() xor 1).toByte() }).next())
        assertNull(opened(LinkCipher.random(32), one).next())
        assertNull(opened(key, byteArrayOf(0x7f, 0, 0, 0)).next()) // "two gigabytes follow"
    }

    // --------------------------------------------------------------------- sound

    @Test fun a_hiccup_on_the_way_costs_old_sound_not_a_growing_delay() {
        val b = Backlog(most = 10, keep = 3)
        for (i in 1..10) b.add(byteArrayOf(i.toByte()))
        assertEquals(1, b.take(0)!![0].toInt()) // ten are still fine
        for (i in 11..12) b.add(byteArrayOf(i.toByte()))
        assertEquals(10, b.take(0)!![0].toInt()) // eleven aren't: the last three go on
        assertEquals(11, b.take(0)!![0].toInt())
        assertEquals(12, b.take(0)!![0].toInt())
        assertNull(b.take(0))
    }

    @Test fun the_delay_a_hiccup_leaves_is_worked_off_between_words() {
        val c = Cushion()
        val word = shorts(3000, -3000)
        val pause = shorts(20, -20)
        assertTrue(c.plays(Cushion.GOOD, pause)) // as it should be
        assertTrue(c.plays(150, word)) // late, but nothing you say is lost for that
        assertFalse(c.plays(150, pause))
        assertFalse(c.plays(Cushion.MOST + 20, word)) // much too late: down to what's good at once
        assertFalse(c.plays(100, word))
        assertTrue(c.plays(Cushion.GOOD, word))
        assertTrue(c.plays(100, word))
    }

    private fun shorts(vararg v: Int) = ByteArray(v.size * 2).also { for (i in v.indices) { it[2 * i] = v[i].toByte(); it[2 * i + 1] = (v[i] shr 8).toByte() } }

    @Test fun other_formats_become_the_one_that_is_sent() {
        assertArrayEquals(shorts(150, -200, 32767), Pcm.mono(shorts(100, 200, -100, -300, 32767, 32767)))
        assertArrayEquals(shorts(0, 0, 0, 10, 20, 30, 20, 10, 0), Pcm.times3(shorts(0, 30, 0), last = 0))
        assertEquals(0, Pcm.loudest(ByteArray(8)))
        assertEquals(32768, Pcm.loudest(shorts(5, -32768, 100)))
    }

    // ---------------------------------------------------------------------- ways

    @Test fun a_way_the_phone_refuses_is_not_tried_again() {
        val tried = TriedWays()
        assertEquals(CallWay.ASSISTANT, tried.refused(CallWay.MUSIC))
        assertEquals(CallWay.VOICE, tried.refused(CallWay.ASSISTANT))
        assertEquals(CallWay.PHONE_MIC, tried.refused(CallWay.VOICE))
        assertEquals(CallWay.MUSIC, TriedWays().refused(CallWay.VOICE)) // it began with that one, because you asked for it
    }

    /** One where Music and Music with the mic on are taken but silent, and the assistant's way is refused. */
    @Test fun they_cant_hear_me_gets_to_the_phones_own_mic_in_the_end() {
        val tried = TriedWays()
        val had = arrayListOf(CallWay.MUSIC)
        while (had.last() != CallWay.PHONE_MIC && had.size < 10) {
            tried.unheard(had.last())
            val asked = CallWay.values()[had.last().ordinal + 1] // (the laptop's After)
            had.add(if (asked == CallWay.ASSISTANT) tried.refused(asked) else asked)
        }
        assertEquals(listOf(CallWay.MUSIC, CallWay.MUSIC_MIC_ON, CallWay.VOICE, CallWay.PHONE_MIC), had)
        tried.unheard(CallWay.PHONE_MIC) // all had their turn: from the start
        assertEquals(CallWay.MUSIC, tried.refused(CallWay.ASSISTANT))
    }

    @Test fun ways_are_numbers_on_the_way_here() {
        // from outside comes a number: one there is
        assertEquals(CallWay.MUSIC, CallWay.of(99))
        assertEquals(CallWay.MUSIC, CallWay.of(-1))
        assertEquals(CallWay.PHONE_MIC, CallWay.of(CallWay.values().size - 1))
        assertTrue(CallWay.values().last().let { !it.micOff && it.usage == 0 }) // the last one always works: you talk into the phone
    }

    @Test fun the_state_of_a_call_is_read_from_what_android_tells() {
        val none = "  mCallState=0\n  mRingingCallState=0\n  mForegroundCallState=0\n  mBackgroundCallState=0\n"
        assertEquals(false, CallState.active(none + none))
        assertEquals(false, CallState.active(none + none.replace("mForegroundCallState=0", "mForegroundCallState=3"))) // it rings over there
        assertEquals(true, CallState.active(none.replace("mForegroundCallState=0", "mForegroundCallState=1") + none))
        assertNull(CallState.active("nothing of the kind")) // an Android that says it another way
    }
}
