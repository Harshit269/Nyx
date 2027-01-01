package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.media.AudioAttributes
import android.media.AudioManager
import android.net.wifi.WifiManager
import android.os.Build
import android.os.PowerManager
import org.json.JSONObject
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.LinkedBlockingDeque
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.concurrent.thread

/**
 * A call's sound on the laptop without Bluetooth: over the cable or Wi-Fi, like everything else here.
 *
 * Android lets no app hear or speak in a call, but it does let programs started over USB debugging. So the
 * laptop starts a small helper that way ([CallHelper], part of Nyx itself). It comes to Nyx's inner door and
 * waits there until the phone restarts. When a call wants the laptop, Nyx passes the sound on between the two,
 * sealed for its way through the air like every other stream.
 */
object CallWire {
    /** What the helper needs of Android came with 12. */
    val possible = Build.VERSION.SDK_INT >= 31

    private const val CHANNEL = "callsound"
    const val NOTIF_ID = 4721

    @Volatile private var helper: Helper? = null
    @Volatile private var wire: Wire? = null
    @Volatile private var lastId = 0

    /** A helper is waiting: the next call can use the laptop, Bluetooth or not. */
    val ready get() = helper != null
    /** This call's sound is on the laptop right now. */
    val on get() = wire?.live == true

    /** For what else it does: see [ScreenWire]. */
    fun tell(what: Int, data: ByteArray = HelperTalk.NOTHING) { helper?.send(what, data) }

    // ------------------------------------------------------------------ the helper

    /** [laptop]: the id of the one that sent it. */
    internal class Helper(private val s: Socket, private val talk: HelperTalk.Line, val laptop: String) {
        private val waiting = LinkedBlockingQueue<HelperTalk.Piece>()
        @Volatile private var gone = false
        /** It has switched the phone's own mic off, and hasn't put it back yet. */
        @Volatile var micOff = false
        /** The last time it said anything. */
        @Volatile var heardAt = 0L

        init {
            thread(name = "nyx-to-helper") {
                try {
                    while (true) {
                        val p = waiting.take()
                        if (gone) break
                        talk.write(p.what, p.data)
                        if (waiting.isEmpty()) talk.flush()
                    }
                } catch (e: IOException) { close() }
            }
        }

        /**
         * In its turn, by the thread above: a call ends on the window's thread, and from there Android lets nothing out to
         * a socket (it ends the app instead). False when the helper is gone.
         */
        fun send(what: Int, data: ByteArray = HelperTalk.NOTHING): Boolean {
            if (what != HelperTalk.SOUND || waiting.size < 25) waiting.add(HelperTalk.Piece(what, data)) // (stuck: sound that late is worth nothing)
            return !gone
        }

        fun close() {
            gone = true
            waiting.add(HelperTalk.Piece(0, HelperTalk.NOTHING)) // so that the thread sees it
            try { s.close() } catch (e: Exception) {}
        }
    }

    /**
     * Somebody at the inner door says it's the helper. It's let in once it has proved that a laptop paired
     * with this phone sent it, and is served here until it's gone. ([letIn] is told when it's in.)
     */
    fun serve(c: LinkService, s: Socket, input: InputStream, said: JSONObject, nPhone: ByteArray, letIn: () -> Unit) {
        val key = Pairing.laptop(c, said.optString("laptop"))?.let { SecretBox.open(it.getString("secret")) }?.let { HelperTalk.key(LinkCipher.unb64(it)) }
        val answer = HelperTalk.answer(said, key, nPhone)
        s.getOutputStream().write(((answer ?: HelperTalk.NO) + "\n").toByteArray(Charsets.UTF_8))
        if (answer == null || key == null) return
        s.soTimeout = 0 // it may wait there for weeks
        letIn()
        val talk = HelperTalk.nyxLine(input, s.getOutputStream(), key, nPhone, LinkCipher.unb64(said.getString("n")))
        val part = said.optString("part")
        if (part.isNotEmpty()) { s.receiveBufferSize = 64 * 1024; s.use { ScreenWire.serve(part, talk) }; return }
        val h = Helper(s, talk, said.optString("laptop"))
        // one is enough: the one in a call stays, else the newest
        synchronized(this) { if (helper != null && wire?.helper === helper) h else helper.also { helper = h } }?.send(HelperTalk.QUIT)
        android.util.Log.i("Nyx", "calls: the helper is here")
        CallSound.changed(c)
        try {
            while (true) {
                val p = talk.read() ?: break
                h.heardAt = android.os.SystemClock.elapsedRealtime()
                val w = wire?.takeIf { it.helper === h }
                when (p.what) {
                    HelperTalk.SOUND -> w?.heard(p.data)
                    HelperTalk.NOTE -> {
                        val o = JSONObject(String(p.data, Charsets.UTF_8))
                        when (o.optString("is")) {
                            "mic" -> { h.micOff = o.optBoolean("off"); w?.show() }
                            "screen" -> ScreenWire.trouble(o)
                            "log" -> c.send(o.put("t", "call_wire_note").put("id", lastId)) // (it comes when the call is over)
                            else -> w?.note(o)
                        }
                    }
                }
            }
        } finally {
            h.close()
            synchronized(this) { if (helper === h) helper = null }
            wire?.takeIf { it.helper === h }?.end("helper")
            if (helper == null) ScreenWire.helperGone()
            // it ended halfway through a call: nobody but Nyx knows that the mic is still off
            if (h.micOff) try { c.getSystemService(AudioManager::class.java).isMicrophoneMute = false } catch (e: Exception) {}
            android.util.Log.i("Nyx", "calls: the helper is gone")
            CallSound.changed(c)
        }
    }

    /** The helper has nobody to work for any more. [laptop]: only if that one sent it; null: whoever did. */
    fun sendHome(laptop: String? = null) { helper?.takeIf { laptop == null || it.laptop == laptop }?.send(HelperTalk.QUIT) }

    /** Nyx itself stops: the helper comes back when it runs again. */
    fun leave() { helper?.close() }

    // ------------------------------------------------------------------ one call

    /**
     * {t:"call_wire"}: the laptop wants this call's sound.
     * [id] is the laptop's number for it: a word about an earlier one that comes late is told apart by that.
     */
    fun begin(svc: LinkService, id: Int, key: ByteArray, micKey: ByteArray, way: Int, sure: Boolean) {
        val h = helper
        if (h == null || !LinkService.onNetwork) {
            svc.send(JSONObject().put("t", "call_wire_end").put("id", id).put("why", if (h == null) "helper" else "network"))
            return
        }
        val w = Wire(svc, h, id, key, micKey, byteArrayOf(CallWay.of(way).ordinal.toByte(), if (sure) 1 else 0))
        lastId = id
        synchronized(this) { wire.also { wire = w } }?.end("again")
        thread(name = "nyx-call-wire") { w.run() }
    }

    /** The other side can't hear you: the laptop asks for another way in. */
    fun way(id: Int, way: Int) { wire?.takeIf { it.id == id }?.helper?.send(HelperTalk.WAY, byteArrayOf(CallWay.of(way).ordinal.toByte())) }

    /** You switched your mic off on the laptop, or on again. The phone's own may be in the call as well. */
    fun mute(id: Int, off: Boolean) { wire?.takeIf { it.id == id }?.helper?.send(HelperTalk.MUTE, byteArrayOf(if (off) 1 else 0)) }

    /** [id] null: whichever is on. */
    fun end(why: String, id: Int? = null) { wire?.takeIf { id == null || it.id == id }?.end(why) }

    private class Wire(val svc: LinkService, val helper: Helper, val id: Int, val key: ByteArray, val micKey: ByteArray, val how: ByteArray) {
        private val door = ServerSocket(0)
        private val waiting = Backlog()
        private val awake = svc.getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "nyx:call")
        @Volatile private var laptop: Socket? = null
        @Volatile private var over = false
        /** Sound has come from the call. */
        @Volatile var live = false
            private set

        fun run() {
            var why = "lost"
            val wifi = WifiAwake.take(svc, "nyx:call")
            try {
                awake.acquire(4 * 60 * 60 * 1000L)
                door.soTimeout = 8_000
                svc.send(JSONObject().put("t", "call_wire_ready").put("id", id).put("port", door.localPort))
                val s = door.accept()
                val asked = android.os.SystemClock.elapsedRealtime()
                synchronized(this) { // as end() does: its STOP never comes before this START, which would then run on for nobody
                    if (over) { s.close(); return }
                    laptop = s
                    helper.send(HelperTalk.START, how)
                }
                s.tcpNoDelay = true
                s.sendBufferSize = 16 * 1024 // a sixth of a second: what waits longer is left out, not sent late
                // the laptop always sends, silence too: quiet for this long, it's gone, and the call goes back to the phone
                s.soTimeout = 5_000 // (a Bluetooth headset's mic takes it a while to open)
                thread(name = "nyx-call-out") { toLaptop(s) }
                val mic = SealedIn(micKey, DataInputStream(s.getInputStream().buffered(8 * 1024)))
                while (!over) {
                    val pcm = mic.next() ?: break
                    if (!helper.send(HelperTalk.SOUND, pcm)) break
                    // it answers at once: one that doesn't is stuck, and the laptop starts another
                    if (helper.heardAt < asked && android.os.SystemClock.elapsedRealtime() - asked > 5_000) { why = "helper"; helper.close(); break }
                }
            } catch (e: Exception) {
            } finally {
                end(why)
                WifiAwake.give(wifi)
                try { if (awake.isHeld) awake.release() } catch (e: Exception) {}
            }
        }

        private fun toLaptop(s: Socket) {
            try {
                val out = s.getOutputStream()
                val seal = SealedOut(key)
                while (!over) out.write(seal.seal(waiting.take(500) ?: continue))
            } catch (e: Exception) { end("lost") }
        }

        /** 20 ms of the other side's voice. */
        fun heard(pcm: ByteArray) {
            waiting.add(pcm)
            if (live || over) return
            live = true
            show()
            CallSound.changed(svc)
        }

        /** What the helper says about it. */
        fun note(o: JSONObject) {
            if (over) return
            when (o.optString("is")) {
                "over", "none", "emergency", "helper" -> end(o.getString("is"))
                else -> svc.send(o.put("t", "call_wire_note").put("id", id))
            }
        }

        fun end(why: String) {
            synchronized(this) { if (over) return; over = true }
            helper.send(HelperTalk.STOP)
            try { door.close() } catch (e: Exception) {}
            try { laptop?.close() } catch (e: Exception) {}
            svc.send(JSONObject().put("t", "call_wire_end").put("id", id).put("why", why))
            val last = synchronized(CallWire) { (wire === this).also { if (it) wire = null } }
            if (!last) return
            try { svc.getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
            CallSound.changed(svc)
        }

        /** Whoever picks the phone up has to see where the call's sound is (and that the phone's mic is off, when it is), and how to get it back. */
        fun show() {
            if (!live || over) return
            val nm = svc.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Calls on the laptop", NotificationManager.IMPORTANCE_LOW))
            val back = PendingIntent.getBroadcast(svc, 47, Intent(svc, BackReceiver::class.java), PendingIntent.FLAG_IMMUTABLE)
            val n = Live.dress(svc, Notification.Builder(svc, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle("This call is on your laptop")
                .setContentText(if (helper.micOff) "This phone's own mic is off meanwhile." else null)
                .setOngoing(true)
                .addAction(Notification.Action.Builder(null, "Talk on the phone", back).build()), Live.SHARE, "Laptop").build()
            try { nm.notify(NOTIF_ID, n) } catch (e: Exception) {}
            if (over) nm.cancel(NOTIF_ID)
        }
    }

    /** "Talk on the phone" on that notification. */
    class BackReceiver : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) = end("phone")
    }
}

/**
 * How the laptop's mic gets into a call. Which of these a phone's sound driver takes differs from maker to
 * maker, and only the other side can hear whether it did.
 */
enum class CallWay(val usage: Int, val micOff: Boolean) {
    /** Like the music some phones play into a call. The phone's own mic is off, or the other side would hear the room there too. */
    MUSIC(AudioAttributes.USAGE_MEDIA, true),
    /** On some phones "mic off" silences everything that goes out. */
    MUSIC_MIC_ON(AudioAttributes.USAGE_MEDIA, false),
    /** Android's own way for whoever takes calls for you (USAGE_CALL_ASSISTANT, which apps don't get to see). */
    ASSISTANT(17, true),
    VOICE(AudioAttributes.USAGE_VOICE_COMMUNICATION, true),
    /** None: hear on the laptop, talk into the phone. */
    PHONE_MIC(0, false);

    companion object {
        fun of(n: Int) = values().getOrElse(n) { MUSIC }
    }
}

/** Which ways have had their turn in this call. */
class TriedWays {
    private val gone = HashSet<CallWay>()

    /** The phone won't have [w]: what to try next. */
    fun refused(w: CallWay): CallWay {
        gone.add(w)
        return listOf(CallWay.MUSIC, CallWay.ASSISTANT, CallWay.VOICE).firstOrNull { it !in gone } ?: CallWay.PHONE_MIC
    }

    /** You say that they can't hear you this way. (After the last one, all get another turn.) */
    fun unheard(w: CallWay) { if (w == CallWay.PHONE_MIC) gone.clear() else gone.add(w) }
}

/**
 * What becomes of each piece of sound: with too little waiting to be heard it stutters, with too much you talk
 * over each other. The delay left by a hiccup on the way is worked off in the pauses between words.
 */
class Cushion {
    private var skipping = false

    /** Whether to play this piece, with [left] ms still waiting before it. */
    fun plays(left: Int, pcm: ByteArray): Boolean {
        if (left > MOST) skipping = true else if (left <= GOOD) skipping = false
        return !skipping && (left <= GOOD + 20 || Pcm.loudest(pcm) > QUIET)
    }

    companion object {
        /** In ms. Below the first, silence has to fill in. */
        const val LOW = 25
        const val GOOD = 60
        const val MOST = 180
        private const val QUIET = 400
    }
}

/** Sound waiting for its turn, 20 ms a piece. When too many have piled up the oldest are left out, or you'd talk over each other. */
class Backlog(private val most: Int = 10, private val keep: Int = 3) {
    private val q = LinkedBlockingDeque<ByteArray>()

    fun add(pcm: ByteArray) {
        q.add(pcm)
        if (q.size > most) while (q.size > keep) q.poll() ?: break
    }

    /** The next piece, waiting for one up to [ms]. */
    fun take(ms: Long): ByteArray? = q.poll(ms, TimeUnit.MILLISECONDS)
}

/** What's sent both ways: 48 kHz, mono, 16 bit. */
object Pcm {
    const val RATE = 48000
    /** 20 ms, in bytes. */
    const val FRAME = RATE / 50 * 2

    private fun at(b: ByteArray, i: Int) = (b[2 * i].toInt() and 0xff) or (b[2 * i + 1].toInt() shl 8)
    private fun put(b: ByteArray, i: Int, v: Int) { b[2 * i] = v.toByte(); b[2 * i + 1] = (v shr 8).toByte() }

    /** Both ears into one. */
    fun mono(stereo: ByteArray) = ByteArray(stereo.size / 4 * 2).also { for (i in 0 until it.size / 2) put(it, i, (at(stereo, 2 * i) + at(stereo, 2 * i + 1)) / 2) }

    /** 16 kHz to 48: in a straight line from one sample to the next. [last] is the one before these. */
    fun times3(b: ByteArray, last: Int) = ByteArray(b.size * 3).also {
        var was = last
        for (i in 0 until b.size / 2) {
            val now = at(b, i)
            put(it, 3 * i, was + (now - was) / 3); put(it, 3 * i + 1, was + (now - was) * 2 / 3); put(it, 3 * i + 2, now)
            was = now
        }
    }

    fun lastOf(b: ByteArray) = at(b, b.size / 2 - 1)

    /** 0 is silence, 32768 as loud as it gets. */
    fun loudest(b: ByteArray): Int { var m = 0; for (i in 0 until b.size / 2) m = maxOf(m, Math.abs(at(b, i))); return m }
}

/** Seals sound for the laptop, and what Nyx and its helper say: length, 12-byte nonce, AES-256-GCM. A key is used for one call (or meeting) and one direction only. */
class SealedOut(key: ByteArray) {
    private val spec = SecretKeySpec(key, "AES")
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private var counter = 0L

    fun seal(pcm: ByteArray): ByteArray {
        val packet = ByteArray(4 + 12 + pcm.size + 16)
        val b = java.nio.ByteBuffer.wrap(packet)
        b.putInt(packet.size - 4).putInt(0).putLong(++counter)
        cipher.init(Cipher.ENCRYPT_MODE, spec, GCMParameterSpec(128, packet, 4, 12))
        cipher.doFinal(pcm, 0, pcm.size, packet, 16)
        return packet
    }
}

/** Opens what the other side sealed. */
class SealedIn(key: ByteArray, private val input: DataInputStream, private val most: Int = 64 * 1024) {
    private val spec = SecretKeySpec(key, "AES")
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private var last = 0L

    /** The next piece; null at the end, and for anything the other side didn't send just now. */
    fun next(): ByteArray? = try {
        val len = input.readInt()
        if (len < 12 + 16 || len > most) null
        else {
            val b = ByteArray(len)
            input.readFully(b)
            val counter = java.nio.ByteBuffer.wrap(b, 4, 8).long
            if (counter <= last) null
            else {
                cipher.init(Cipher.DECRYPT_MODE, spec, GCMParameterSpec(128, b, 0, 12))
                cipher.doFinal(b, 12, len - 12).also { last = counter }
            }
        }
    } catch (e: EOFException) { null } catch (e: java.security.GeneralSecurityException) { null }
}

/**
 * What Nyx and its helper say to each other at the phone's inner door. Any app on the phone can knock there, or
 * sit there in Nyx's place while Nyx isn't running. So first both prove, as at the front doors, that they know
 * the same key. An app in the middle could still pass those proofs on: so all that follows is sealed, with keys
 * made from that key for this one meeting.
 */
object HelperTalk {
    /** Goes up when [CallHelper] has to change: an older one is sent home, and the laptop starts the new one. */
    const val VERSION = 4
    const val NO = "{\"t\":\"nyx_helper_no\"}"
    val NOTHING = ByteArray(0)

    /** To the helper: this call's sound, please. Two bytes: which [CallWay], and 1 when that's known to work here. */
    const val START = 1
    /** To the helper: try this way instead; one byte. */
    const val WAY = 2
    /** To the helper: the call is the phone's own again. */
    const val STOP = 3
    /** To the helper: you're not needed any more. */
    const val QUIT = 4
    /** Both ways: 20 ms of sound. */
    const val SOUND = 5
    /** From the helper: JSON. */
    const val NOTE = 6
    /** To the helper: whether you switched your mic off on the laptop; one byte. */
    const val MUTE = 7
    /** To the helper: show the screen on the laptop (JSON: which time this is, how big the screen is, what the laptop asked for), or nothing: no longer. From it: a piece of video. */
    const val SCREEN = 8
    /** To the helper: whether what the phone plays goes to the laptop too; one byte. */
    const val SCREEN_SOUND = 9

    class Piece(val what: Int, val data: ByteArray) {
        fun at(i: Int) = data.getOrElse(i) { 0 }.toInt()
    }

    /** The way between the two, once they know each other: pieces, one byte what it is and the rest. */
    class Line(input: InputStream, output: OutputStream, outKey: ByteArray, inKey: ByteArray) {
        private val out = BufferedOutputStream(output, 4096)
        private val seal = SealedOut(outKey)
        private val open = SealedIn(inKey, DataInputStream(input), 8 * 1024 * 1024) // (a whole picture is one piece)

        fun write(what: Int, data: ByteArray = NOTHING) = out.write(seal.seal(byteArrayOf(what.toByte()) + data))
        fun flush() = out.flush()

        /** Null when the other side is gone, and for anything it didn't say itself. */
        fun read(): Piece? = try {
            open.next()?.takeIf { it.isNotEmpty() }?.let { Piece(it[0].toInt(), it.copyOfRange(1, it.size)) }
        } catch (e: IOException) { null }
    }

    /** Nyx's end of it. ([nPhone], [n]: what each had made up for this meeting.) */
    fun nyxLine(input: InputStream, out: OutputStream, key: ByteArray, nPhone: ByteArray, n: ByteArray) =
        Line(input, out, LinkCipher.mac(key, "S", nPhone, n), LinkCipher.mac(key, "T", nPhone, n))

    /** The helper's end. */
    fun helperLine(input: InputStream, out: OutputStream, key: ByteArray, nPhone: ByteArray, n: ByteArray) =
        Line(input, out, LinkCipher.mac(key, "T", nPhone, n), LinkCipher.mac(key, "S", nPhone, n))

    /** The helper's key, made from what the pairing agreed on. (That itself it never gets.) */
    fun key(secret: ByteArray) = LinkCipher.mac(secret, "C", "nyx calls".toByteArray(), NOTHING)

    /** Nyx's side: the line that lets the helper in, or null. */
    fun answer(said: JSONObject, key: ByteArray?, nPhone: ByteArray): String? {
        if (key == null || said.optInt("v") != VERSION) return null
        val n = LinkCipher.unb64(said.getString("n"))
        if (n.size != 16 || !LinkCipher.same(LinkCipher.unb64(said.getString("mac")), LinkCipher.mac(key, "H", nPhone, n))) return null
        return JSONObject().put("t", "nyx_helper_ok").put("mac", LinkCipher.b64(LinkCipher.mac(key, "A", n, nPhone))).toString()
    }

    /** Whom the helper met: Nyx (and [line] is the way to it), nobody it can believe (yet), or Nyx saying it can [go]. */
    class Met(val line: Line? = null, val go: Boolean = false)

    /** The helper's side. [part]: it's in already, and this is a way of its own for that. */
    fun knock(input: InputStream, out: OutputStream, laptop: String, key: ByteArray, version: Int = VERSION, part: String = ""): Met {
        val lines = LineIn(input)
        lines.maxLen = 16 * 1024
        fun line() = try { JSONObject(lines.readLine() ?: "{}") } catch (e: org.json.JSONException) { JSONObject() }
        val nPhone = try { LinkCipher.unb64(line().optString("n")) } catch (e: IllegalArgumentException) { NOTHING }
        if (nPhone.size != 16) return Met()
        val n = LinkCipher.random(16)
        out.write((JSONObject().put("t", "nyx_helper").put("laptop", laptop).put("v", version).put("part", part).put("n", LinkCipher.b64(n))
            .put("mac", LinkCipher.b64(LinkCipher.mac(key, "H", nPhone, n))).toString() + "\n").toByteArray())
        out.flush()
        val a = line()
        if (a.optString("t") == "nyx_helper_no") return Met(go = true)
        val proof = try { LinkCipher.unb64(a.optString("mac")) } catch (e: IllegalArgumentException) { NOTHING }
        return if (LinkCipher.same(proof, LinkCipher.mac(key, "A", n, nPhone))) Met(helperLine(input, out, key, nPhone, n)) else Met()
    }
}

/** How far a call has got, from what Android's own report says about it. */
object CallState {
    private val FOREGROUND = Regex("mForegroundCallState=(\\d+)")

    /** Two people can talk; null when the report doesn't say. (Android's 1 is "active"; dialling and ringing over there are 3 and 4.) */
    fun active(report: String): Boolean? = FOREGROUND.findAll(report).map { it.groupValues[1] == "1" }.toList().takeIf { it.isNotEmpty() }?.any { it }
}
