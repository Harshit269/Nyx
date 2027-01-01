package com.amak.phonebridge

import android.annotation.SuppressLint
import android.annotation.TargetApi
import android.content.AttributionSource
import android.content.Context
import android.content.ContextWrapper
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.AudioTimestamp
import android.media.AudioTrack
import android.media.MediaRecorder
import android.os.Build
import android.os.Looper
import android.os.Process
import android.os.SystemClock
import android.util.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.File
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread
import kotlin.system.exitProcess

/**
 * The small program at a call's own sound. Android keeps that from every app, but not from what is started
 * over USB debugging. So the laptop starts this out of Nyx's own APK, once after each restart of the phone. It's
 * no part of the running app: it has no screen and no service, comes to Nyx's inner door and waits there
 * ([CallWire] is the other side of it). What it hears goes to Nyx and nowhere else, and only while Nyx asks.
 * It can show the screen as well: [ScreenHelper].
 */
@TargetApi(31)
@SuppressLint("PrivateApi", "MissingPermission") // it runs as the user "shell", which may
object CallHelper {
    private const val TAG = "NyxCalls"

    /** Why there's no getting at the sound on this phone; said when a call wants it. */
    private var trouble = ""
    private lateinit var shell: Context
    private lateinit var am: AudioManager

    @JvmStatic
    fun main(args: Array<String>) {
        // which laptop sent it, and its key. (Not as arguments: any program can read those in the list of running ones.)
        val said = (readlnOrNull() ?: return).trim().split(' ')
        if (said.size != 2 || Build.VERSION.SDK_INT < 31) return
        Thread.setDefaultUncaughtExceptionHandler { _, e -> Log.e(TAG, "ended", e); exitProcess(1) } // (Nyx switches the phone's mic back on then)
        Looper.prepareMainLooper()
        try {
            val activities = Class.forName("android.app.ActivityThread")
            shell = Shell(activities.getMethod("getSystemContext").invoke(activities.getMethod("systemMain").invoke(null)) as Context)
            am = AudioManager::class.java.getDeclaredConstructor(Context::class.java).apply { isAccessible = true }.newInstance(shell)
        } catch (e: Exception) { trouble = (e.cause ?: e).toString() }
        thread(name = "door") { stay(said[0], LinkCipher.unb64(said[1])); exitProcess(0) }
        Looper.loop()
    }

    /** Android's sound parts want to know who's asking. */
    private class Shell(base: Context) : ContextWrapper(base) {
        override fun getPackageName() = "com.android.shell"
        override fun getOpPackageName() = "com.android.shell"
        override fun getApplicationContext(): Context = this
        override fun getAttributionSource() = AttributionSource.Builder(Process.myUid()).setPackageName(packageName).build()
    }

    /** Goes to Nyx's inner door, and back there whenever Nyx was away for a while (updated, say). Returns when it isn't needed any more. */
    private fun stay(laptop: String, key: ByteArray) {
        val own = File(System.getProperty("java.class.path").orEmpty())
        var pause = 1L
        var seen = SystemClock.elapsedRealtime()
        while (true) {
            try {
                Socket().use { s ->
                    s.connect(InetSocketAddress("127.0.0.1", LinkService.TCP_PORT), 3000)
                    s.tcpNoDelay = true
                    s.soTimeout = 10_000
                    val input = BufferedInputStream(s.getInputStream())
                    val met = HelperTalk.knock(input, s.getOutputStream(), laptop, key)
                    if (met.go) return
                    if (met.line != null) {
                        s.soTimeout = 0
                        if (!serve(met.line) { way(laptop, key, it) }) return
                        pause = 1
                        seen = SystemClock.elapsedRealtime()
                    }
                }
            } catch (e: IOException) {
            }
            if (!own.exists() && SystemClock.elapsedRealtime() - seen > 10 * 60_000) return // Nyx was removed from this phone
            Thread.sleep(pause * 1000)
            pause = minOf(pause * 2, 30)
        }
    }

    /** One more way to Nyx, for [part] only. */
    private fun way(laptop: String, key: ByteArray, part: String): ScreenHelper.Way {
        val s = Socket()
        try {
            s.sendBufferSize = 64 * 1024 // on a slow Wi-Fi pictures mustn't queue up here: the film falls behind then
            s.connect(InetSocketAddress("127.0.0.1", LinkService.TCP_PORT), 3000)
            s.tcpNoDelay = true
            s.soTimeout = 10_000
            val line = HelperTalk.knock(BufferedInputStream(s.getInputStream()), s.getOutputStream(), laptop, key, part = part).line ?: throw IOException("not let in")
            return ScreenHelper.Way(line, s)
        } catch (e: Exception) { s.close(); throw e }
    }

    /** Does what Nyx says, until it's gone. False: Nyx doesn't need it any more. */
    private fun serve(nyx: HelperTalk.Line, way: (String) -> ScreenHelper.Way): Boolean {
        val say = { what: Int, data: ByteArray ->
            try { synchronized(nyx) { nyx.write(what, data); nyx.flush() } } catch (e: IOException) {} // (the next read says so, too)
        }
        var call: Call? = null
        var screen: ScreenHelper? = null
        try {
            while (true) {
                val p = nyx.read() ?: return true
                when (p.what) {
                    HelperTalk.START -> { call?.end(); call = Call(CallWay.of(p.at(0)), p.at(1) == 1, say) }
                    HelperTalk.WAY -> call?.let { it.way = CallWay.of(p.at(0)); it.talking = true } // (whoever says "they can't hear me" is talking to somebody)
                    HelperTalk.MUTE -> call?.mute(p.at(0) == 1)
                    HelperTalk.SOUND -> call?.said?.add(p.data)
                    HelperTalk.STOP -> { call?.end(); call = null }
                    HelperTalk.SCREEN -> {
                        val o = if (p.data.isEmpty()) null else JSONObject(String(p.data, Charsets.UTF_8))
                        val id = o?.optInt("id")
                        if (screen?.id != id) {
                            screen?.end()
                            screen = id?.let { ScreenHelper(it, { shell }, { am }, way) { sound, what ->
                                say(HelperTalk.NOTE, JSONObject().put("is", "screen").put("id", it).put("sound", sound).put("what", what).toString().toByteArray())
                            } }
                        }
                        if (o != null) screen?.show(o.getInt("w"), o.getInt("h"), o.getInt("side"), o.getInt("fps"))
                    }
                    HelperTalk.SCREEN_SOUND -> screen?.sound(p.at(0) == 1)
                    HelperTalk.QUIT -> return false
                }
            }
        } finally { call?.end(); screen?.end() }
    }

    /** What a program on the phone prints. */
    private fun ask(vararg command: String): String = try {
        ProcessBuilder(*command).redirectErrorStream(true).start().let { p -> p.outputStream.close(); p.inputStream.bufferedReader().use { it.readText() } }
    } catch (e: IOException) { "" }

    /** One call. [sure]: the way it starts with is known to work on this phone, so nothing is tried or looked at. */
    private class Call(private val start: CallWay, private val sure: Boolean, private val say: (Int, ByteArray) -> Unit) {
        /** From the laptop's mic. */
        val said = Backlog(most = 25, keep = 3)
        @Volatile var way = start
        @Volatile private var over = false
        /** Nyx ended it, and knows: a late "over" would be taken for the next call's. */
        @Volatile private var told = false
        /** They have picked up over there. */
        @Volatile var talking = false
        @Volatile private var ear: AudioRecord? = null
        /** The laptop's mic is in the call in place of the phone's. (Both, and they'd hear the room twice.) */
        private var replaced = false
        /** You switched your mic off on the laptop: then they mustn't hear you through the phone's either. */
        private var muted = false
        private var micOff = false
        private val tried = TriedWays()
        private val began = stamp()
        private val work = thread(name = "call") { run() }

        private fun tell(what: String, vararg more: Pair<String, Any?>) =
            say(HelperTalk.NOTE, JSONObject().put("is", what).also { o -> more.forEach { (k, v) -> o.put(k, v) } }.toString().toByteArray())

        private fun run() {
            tell("begun")
            var why = "over"
            val parts = ArrayList<Thread>()
            try {
                if (trouble.isNotEmpty()) throw IOException(trouble)
                // (answered on the laptop: Android isn't quite in the call yet)
                val until = SystemClock.elapsedRealtime() + 12_000
                while (am.mode != AudioManager.MODE_IN_CALL) {
                    if (over) return
                    if (SystemClock.elapsedRealtime() > until) { why = "none"; return }
                    Thread.sleep(50)
                }
                if (emergency()) { why = "emergency"; return }
                talking = CallState.active(ask("dumpsys", "-t", "3", "telephony.registry")) != false
                parts.add(thread(name = "ear") { guard { listen() } })
                parts.add(thread(name = "mouth") { guard { speak() } })
                var out = 0
                var look = 0
                var round = 0
                while (!over) {
                    Thread.sleep(250)
                    if (++round % 4 == 0 && emergency()) { why = "emergency"; return } // dialled on the phone meanwhile: that one's for the phone's own mic
                    if (am.mode == AudioManager.MODE_IN_CALL) out = 0 else if (++out == 6) return
                    if (!talking && ++look % 3 == 0) talking = CallState.active(ask("dumpsys", "-t", "3", "telephony.registry")) != false
                }
            } catch (e: Exception) {
                tell("trouble", "what" to e.toString())
                why = "helper"
            } finally {
                close()
                parts.forEach { it.join(1000) }
                if (!sure && parts.size > 0) complaints(began, "WEF").map { it.replace(PID, ":").take(160) }.distinct().take(20).let { if (it.isNotEmpty()) tell("log", "lines" to JSONArray(it)) }
                if (!told) tell(why)
            }
        }

        /** A busy phone mustn't chop the call up. */
        private fun urgent() = try { Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO) } catch (e: Exception) {}

        private fun guard(part: () -> Unit) {
            try { part() } catch (e: Exception) { if (!over) tell("trouble", "what" to e.toString()) }
        }

        private fun close() {
            over = true
            mics()
            try { ear?.stop() } catch (e: Exception) {} // or it waits for a call that says nothing more
        }

        /** The call is the phone's own again. */
        fun end() { told = true; close(); work.join(1500) }

        private fun emergency() = try {
            shell.getSystemService(Context.TELECOM_SERVICE).let { it.javaClass.getMethod("isInEmergencyCall").invoke(it) == true }
        } catch (e: ReflectiveOperationException) { false }

        /** The phone's own mic: off or on, whatever is right now. */
        @Synchronized private fun mics() {
            val off = !over && (replaced || muted)
            if (off == micOff || off && am.isMicrophoneMute) return // (you had muted it yourself: then it stays that way)
            if (off) tell("mic", "off" to true) // first, so that Nyx can put it back if this ends halfway
            am.isMicrophoneMute = off
            micOff = off
            if (!off) tell("mic", "off" to false)
        }

        @Synchronized private fun replace(on: Boolean) { replaced = on; mics() }
        @Synchronized fun mute(on: Boolean) { muted = on; mics() }

        // ------------------------------------------------------------ their voice

        private fun listen() {
            urgent()
            // most phones have the first; what a driver doesn't do shows as an error, or as nothing but silence
            val kinds = listOf(Pcm.RATE to AudioFormat.CHANNEL_IN_MONO, Pcm.RATE to AudioFormat.CHANNEL_IN_STEREO, 16000 to AudioFormat.CHANNEL_IN_MONO)
            var kind = 0
            var fails = 0
            var heard = false
            while (!over) {
                val (rate, mask) = kinds[kind % kinds.size]
                val early = !talking
                try {
                    val r = hear(rate, mask)
                    try {
                        val piece = ByteArray(rate / 50 * 2 * Integer.bitCount(mask))
                        val since = SystemClock.elapsedRealtime()
                        var last = 0
                        while (!over) {
                            val n = r.read(piece, 0, piece.size, AudioRecord.READ_BLOCKING)
                            if (n < 0) throw IOException("read $n")
                            if (n < piece.size) { Thread.sleep(5); continue } // (stopped)
                            val pcm = when { rate != Pcm.RATE -> Pcm.times3(piece, last).also { last = Pcm.lastOf(piece) }; mask != AudioFormat.CHANNEL_IN_MONO -> Pcm.mono(piece); else -> piece }
                            say(HelperTalk.SOUND, pcm)
                            if (heard) continue
                            if (Pcm.loudest(pcm) > 0) { heard = true; tell("hear", "kind" to kind, "after" to SystemClock.elapsedRealtime() - since) }
                            else if (early && talking) break // it was opened while it rang over there: some drivers want that again now
                            else if (talking && fails < 3 && SystemClock.elapsedRealtime() - since > 4000) { fails++; kind++; break }
                        }
                    } finally { ear = null; r.release() }
                } catch (e: Exception) {
                    if (over) return
                    if (++fails <= 6) tell("trouble", "what" to "hear $kind: $e")
                    kind++
                    Thread.sleep(200L * minOf(fails, 10))
                }
            }
        }

        private fun hear(rate: Int, mask: Int): AudioRecord {
            val r = AudioRecord.Builder().setContext(shell).setAudioSource(MediaRecorder.AudioSource.VOICE_DOWNLINK).setAudioFormat(format(rate, mask))
                .setBufferSizeInBytes(4 * AudioRecord.getMinBufferSize(rate, mask, AudioFormat.ENCODING_PCM_16BIT)).build()
            ear = r
            r.startRecording()
            if (r.recordingState != AudioRecord.RECORDSTATE_RECORDING) { r.release(); throw IOException("doesn't start") }
            return r
        }

        private fun format(rate: Int, mask: Int) = AudioFormat.Builder().setSampleRate(rate).setChannelMask(mask).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build()

        // ------------------------------------------------------------ yours

        private fun speak() {
            urgent()
            while (!over) {
                if (!talking) { said.take(100); continue } // nobody's there yet, and a way in that's opened now may not hold
                val w = way
                val wrong = try { if (w == CallWay.PHONE_MIC) intoThePhone() else pour(w) } catch (e: Exception) { e.toString() }
                if (over) return
                if (wrong == null) continue
                replace(false) // so they hear you somehow
                tell("refused", "way" to w.ordinal, "what" to wrong)
                val next = tried.refused(w)
                if (way == w) way = next
            }
        }

        private fun intoThePhone(): String? {
            replace(false)
            tell("way", "way" to CallWay.PHONE_MIC.ordinal)
            while (!over && way == CallWay.PHONE_MIC) said.take(200)
            tried.unheard(CallWay.PHONE_MIC)
            return null
        }

        /** Pours the laptop's mic into the call, until it's over or another way is wanted. Says why when the phone won't have it. */
        private fun pour(first: CallWay): String? {
            var w = first
            val known = sure && first == start
            val asked = stamp()
            val t = mouth(w)
            var step = 0
            try {
                val cushion = Cushion()
                val silence = ByteArray(Pcm.FRAME)
                var put = 0
                fun write(pcm: ByteArray) { val n = t.write(pcm, 0, pcm.size, AudioTrack.WRITE_BLOCKING); if (n < 0) throw IOException("write $n"); put += n / 2 }
                t.play()
                repeat(3) { write(silence) }
                val since = SystemClock.elapsedRealtime()
                val driver = AtomicReference<List<String>>()
                var head = 0
                var moved = since
                if (known) { step = 1; driver.set(emptyList()) }
                while (!over) {
                    val want = way
                    if (want.usage != w.usage) break
                    if (want != w) { // only the phone's own mic makes the difference: the sound just goes on
                        tried.unheard(w)
                        w = want
                        if (step > 1) { replace(w.micOff); tell("way", "way" to w.ordinal) }
                    }
                    val now = SystemClock.elapsedRealtime()
                    val at = t.playbackHeadPosition
                    if (at != head) { head = at; moved = now }
                    else if (now - moved > 3000) return if (head == 0) "it stands still" else null // (it did move: the phone changed something under it, and it's made again)
                    // it's in there as far as Android knows, but the driver may have refused it and only say so in the phone's log, at every piece
                    if (step == 0 && now - since > 700) { step = 1; thread { driver.set(complaints(asked, "EF")) } }
                    if (step == 1 && head > 0) driver.get()?.let {
                        if (it.size >= 10) return it.last().replace(PID, ":").take(160)
                        step = if (known) 3 else 2
                        replace(w.micOff)
                        tell("way", "way" to w.ordinal)
                    }
                    if (step == 2 && now - since > 3000) {
                        step = 3
                        val ts = AudioTimestamp()
                        val told = t.getTimestamp(ts)
                        thread { tell("line", "way" to w.ordinal, "routed" to (t.routedDevice?.type ?: -1), "out" to if (told) ts.framePosition / 48 else -1L, "lines" to JSONArray(outputs())) }
                    }
                    val left = (put - at) / (Pcm.RATE / 1000)
                    val pcm = said.take(5)
                    if (pcm != null) { if (cushion.plays(left, pcm)) write(pcm) }
                    else if (left < Cushion.LOW) write(silence)
                }
                tried.unheard(w)
                return null
            } catch (e: IOException) {
                if (step < 2) throw e
                return null // it did work: once more, the same way
            } finally {
                t.release()
                if (!over) Thread.sleep(300) // the next one like it would only be thrown out again and again while the phone still has this one
            }
        }

        private fun mouth(w: CallWay): AudioTrack {
            val a = AudioAttributes.Builder().setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
            // never captured by "Sound on laptop" or the mirror: you'd hear yourself, and it would go round in circles
            a.setAllowedCapturePolicy(AudioAttributes.ALLOW_CAPTURE_BY_NONE)
            if (w == CallWay.ASSISTANT) AudioAttributes.Builder::class.java.getMethod("setSystemUsage", Int::class.java).invoke(a, w.usage) else a.setUsage(w.usage)
            val b = AudioTrack.Builder().setAudioAttributes(a.build()).setAudioFormat(format(Pcm.RATE, AudioFormat.CHANNEL_OUT_MONO)).setBufferSizeInBytes(Pcm.FRAME * 13)
            if (Build.VERSION.SDK_INT >= 34) b.setContext(shell)
            val t = b.build()
            t.setStartThresholdInFrames(Pcm.RATE / 50) // Android would wait until it's full before it plays any of it, and so much is never kept waiting here
            // "into the call" is a device like any other, but Android only has it right for what is sent there while a call is on
            val line = am.getDevices(AudioManager.GET_DEVICES_OUTPUTS).firstOrNull { it.type == AudioDeviceInfo.TYPE_TELEPHONY }
            if ((line == null || !t.setPreferredDevice(line)) && w != CallWay.ASSISTANT) { t.release(); throw IOException(if (line == null) "no such line" else "the line isn't given") }
            return t
        }

        // ------------------------------------------------- for a phone where it doesn't work

        /** What the phone's sound driver and Android's sound parts have complained about since [since]. */
        private fun complaints(since: String, levels: String) = ask("logcat", "-d", "-v", "brief", "-t", since, "*:W").lines()
            .filter { it.length > 2 && it[1] == '/' && it[0] in levels && SOUND_PART.containsMatchIn(it) }

        /** Android's own report about the lines into the call. */
        private fun outputs(): List<String> = ask("dumpsys", "-t", "3", "media.audio_flinger").split(Regex("\n(?=\\S)")).filter { "TELEPHONY_TX" in it }
            .flatMap { it.lines() }.filter { REPORT.containsMatchIn(it) }.map { it.trim().take(160) }.take(16)
    }

    private fun stamp() = SimpleDateFormat("MM-dd HH:mm:ss.SSS", Locale.US).format(Date())

    private val PID = Regex("\\(\\s*\\d+\\):")
    private val SOUND_PART = Regex("^./[^(]*(AHAL|PAL|[Aa]udio|APM)[^(]*\\(")
    private val REPORT = Regex("thread|flags|evices|otal writes|elayed writes|tandby:|ample rate")
}
