package com.amak.phonebridge

import android.annotation.SuppressLint
import android.annotation.TargetApi
import android.content.Context
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Process
import android.util.Log
import android.view.Display
import android.view.Surface
import java.io.Closeable
import java.io.IOException
import java.util.concurrent.Executors
import kotlin.concurrent.thread

/**
 * The helper's part in showing the screen on the laptop (the other side of it is [ScreenWire]): films it, and hears
 * what the phone plays. Each has its own way to Nyx, so that neither waits for the other, and a call for neither.
 */
@TargetApi(31)
@SuppressLint("MissingPermission", "WrongConstant") // see CallHelper; REMOTE_SUBMIX, which the user "shell" may record
internal class ScreenHelper(val id: Int, private val shell: () -> Context, private val am: () -> AudioManager, private val way: (String) -> Way, private val trouble: (Boolean, String) -> Unit) {
    private companion object { const val SUBMIX = 0x8000 } // AudioSystem.DEVICE_OUT_REMOTE_SUBMIX: the way out that's recorded here

    /** To Nyx, for one thing only. */
    class Way(val line: HelperTalk.Line, private val s: Closeable) : Closeable { override fun close() = s.close() }

    @Volatile private var over = false
    private val turn = Executors.newSingleThreadExecutor()
    private val enc = ScreenEncoder()
    private var display: VirtualDisplay? = null
    private var film: Thread? = null
    @Volatile private var out: Way? = null
    @Volatile private var ear: Ear? = null

    /** Films a screen of this size. Once more when the phone has turned. */
    fun show(w: Int, h: Int, side: Int, fps: Int) = turn.execute {
        if (over) return@execute
        try {
            val made = ScreenEncoder.make(w, h, side, fps) ?: throw IOException("no encoder")
            val d = display
            if (d != null) {
                d.resize(made.w, made.h, d.display.let { m -> android.util.DisplayMetrics().also { @Suppress("DEPRECATION") m.getMetrics(it) }.densityDpi })
                d.surface = made.surface
                enc.swap(made.codec)
                return@execute
            }
            enc.swap(made.codec)
            ProcessBuilder("input", "keyevent", "224").start() // a dark screen shows nothing
            // Android's own, which apps don't get to see: a display that shows what another one does
            display = DisplayManager::class.java.getMethod("createVirtualDisplay", String::class.java, Int::class.java, Int::class.java, Int::class.java, Surface::class.java)
                .invoke(null, "Nyx mirror", made.w, made.h, Display.DEFAULT_DISPLAY, made.surface) as VirtualDisplay
            film = thread(name = "screen") { film() }
        } catch (e: Exception) {
            if (display == null) enc.releaseAll()
            trouble(false, (e.cause ?: e).toString())
        }
    }

    private fun film() {
        try {
            way("screen $id").use { o ->
                out = o
                // each piece: [1 = keyframe][8-byte time, microseconds][H.264, Annex B]
                enc.drain({ !over }) { key, pts, data ->
                    o.line.write(HelperTalk.SCREEN, java.nio.ByteBuffer.allocate(9 + data.size).put(if (key) 1 else 0).putLong(pts).put(data).array())
                    o.line.flush()
                }
            }
            if (!over) trouble(false, "the encoder ended")
        } catch (e: Exception) {
            if (!over) trouble(false, e.toString())
        } finally { enc.releaseAll() }
    }

    /** What the phone plays goes to the laptop, and no longer to its own speaker; or there again. */
    fun sound(on: Boolean) {
        ear?.end()
        ear = if (on && !over) Ear() else null
    }

    private inner class Ear {
        @Volatile private var quiet = false
        private val work = thread(name = "screen-sound") {
            Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
            try {
                way("sound $id").use { o ->
                    val mask = AudioFormat.CHANNEL_IN_STEREO
                    val r = AudioRecord.Builder().setContext(shell()).setAudioSource(MediaRecorder.AudioSource.REMOTE_SUBMIX)
                        .setAudioFormat(AudioFormat.Builder().setSampleRate(Pcm.RATE).setChannelMask(mask).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                        .setBufferSizeInBytes(4 * AudioRecord.getMinBufferSize(Pcm.RATE, mask, AudioFormat.ENCODING_PCM_16BIT)).build()
                    try {
                        val speaker = am().getStreamVolume(AudioManager.STREAM_MUSIC)
                        r.startRecording()
                        thread(name = "screen-loud") { allOfIt(speaker) }
                        val piece = ByteArray(2 * Pcm.FRAME)
                        while (!quiet) {
                            val n = r.read(piece, 0, piece.size, AudioRecord.READ_BLOCKING)
                            if (n < piece.size) throw IOException("read $n")
                            o.line.write(HelperTalk.SOUND, piece)
                            o.line.flush()
                        }
                    } finally { r.release() }
                }
            } catch (e: Exception) { if (!quiet) trouble(true, e.toString()) }
        }

        /**
         * Android keeps a volume of its own for this way out, a low one at first. The laptop has its own, so: all of it.
         * The [speaker]'s stays as it is.
         */
        private fun allOfIt(speaker: Int) {
            val m = am()
            val music = AudioManager.STREAM_MUSIC
            val max = m.getStreamMaxVolume(music)
            try {
                ProcessBuilder("cmd", "audio", "set-device-volume", "$music", "$max", "$SUBMIX").start().waitFor()
                // Android 14 and older don't know that command. There, as the volume keys do it: whatever the sound goes to now.
                // So only while that's the laptop, and if it's back at the speaker right after, that one gets its own again.
                val goesTo = AudioManager::class.java.getMethod("getDevicesForStream", Int::class.java)
                for (i in 0 until 40) {
                    if (quiet) return
                    if (goesTo.invoke(m, music) == SUBMIX) {
                        if (m.getStreamVolume(music) >= max) return
                        m.setStreamVolume(music, max, 0)
                        if (goesTo.invoke(m, music) != SUBMIX) m.setStreamVolume(music, speaker, 0)
                        return
                    }
                    Thread.sleep(50)
                }
            } catch (e: Exception) { Log.w("NyxCalls", "screen volume", e) }
        }

        fun end() { quiet = true; work.join(500) }
    }

    fun end() {
        over = true
        sound(false)
        try { out?.close() } catch (e: IOException) {} // or it waits for a slow Wi-Fi
        turn.execute {
            display?.release()
            film?.join(1000)
            enc.releaseAll() // (the phone turned at the very end: a new encoder nobody uses any more)
        }
        turn.shutdown()
    }
}
