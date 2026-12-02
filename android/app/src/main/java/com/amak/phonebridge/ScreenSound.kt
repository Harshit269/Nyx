package com.amak.phonebridge

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.os.Build
import org.json.JSONObject
import java.io.DataInputStream
import java.net.ServerSocket
import java.net.Socket
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * The laptop's sound, playing here while this phone is its second screen: 48 kHz stereo over
 * Wi-Fi, sealed 20 ms at a time with AES-256-GCM under a fresh key sent inside Nyx's link.
 * [onEnd] is called (on its own thread) when it ends by itself, with a word why.
 */
class ScreenSound(private val onEnd: (String) -> Unit) {

    companion object {
        private const val RATE = 48000
        const val FRAME = RATE / 50 * 4 // 20 ms of 16-bit stereo
        /** Further behind than this (a Wi-Fi hiccup) and older sound is dropped, so it keeps up with the picture. */
        private const val TOO_FAR = 10 * FRAME
        private const val BACK_TO = 4 * FRAME

        /** Whether to skip this packet: [skipping] keeps on until it has nearly caught up. */
        fun skip(waiting: Int, skipping: Boolean) = waiting > (if (skipping) BACK_TO else TOO_FAR)
    }

    @Volatile private var running = true
    @Volatile private var server: ServerSocket? = null
    @Volatile private var socket: Socket? = null
    @Volatile private var track: AudioTrack? = null

    @Volatile var muted = false
        set(v) { field = v; applyVolume() }

    /** Quiet for a moment: a call, or an alarm. */
    @Volatile var held = false
        set(v) { field = v; applyVolume() }

    private fun applyVolume() {
        try { track?.setVolume(if (muted || held) 0f else 1f) } catch (e: Exception) {}
    }

    fun start() = Thread { run() }.apply { name = "nyx-screen-sound" }.start()

    private fun run() {
        var why = "The laptop's sound stopped."
        try {
            val key = LinkCipher.random(32)
            val ss = ServerSocket(0)
            server = ss
            ss.soTimeout = 8_000
            LinkService.instance?.send(JSONObject().put("t", "screen_audio").put("port", ss.localPort).put("key", LinkCipher.b64(key)))
            why = "The laptop didn't send its sound. Is its Nyx up to date?"
            val s = ss.accept()
            why = "The laptop's sound stopped."
            try { ss.close() } catch (e: Exception) {}
            socket = s
            s.tcpNoDelay = true
            s.receiveBufferSize = 64 * 1024 // room to notice it is TOO_FAR behind
            s.soTimeout = 5_000 // the laptop sends at least once a second
            play(DataInputStream(s.getInputStream()), s, key)
        } catch (e: Exception) {
        } finally {
            val own = running
            close()
            if (own) onEnd(why)
        }
    }

    private fun play(input: DataInputStream, s: Socket, key: ByteArray) {
        val attrs = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MOVIE)
        // never captured back by "Sound on laptop", or it would go round in circles
        if (Build.VERSION.SDK_INT >= 29) attrs.setAllowedCapturePolicy(AudioAttributes.ALLOW_CAPTURE_BY_NONE)
        val fmt = AudioFormat.Builder().setSampleRate(RATE).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
            .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).build()
        val min = AudioTrack.getMinBufferSize(RATE, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT)
        val t = AudioTrack.Builder().setAudioAttributes(attrs.build()).setAudioFormat(fmt)
            .setBufferSizeInBytes(maxOf(min, 6 * FRAME)).setTransferMode(AudioTrack.MODE_STREAM)
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY).build()
        track = t
        applyVolume()
        val gap = ByteArray(3 * FRAME)
        t.write(gap, 0, gap.size)
        t.play()
        val spec = SecretKeySpec(key, "AES")
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        var last = 0L
        var dry = t.underrunCount
        var skipping = false
        while (running) {
            val len = input.readInt()
            if (len < 12 + 16 || len > 12 + 16 + 64 * 1024) break
            val buf = ByteArray(len)
            input.readFully(buf)
            var counter = 0L
            for (i in 4 until 12) counter = (counter shl 8) or (buf[i].toLong() and 0xff)
            if (counter <= last) break // replayed or reordered: not the laptop
            cipher.init(Cipher.DECRYPT_MODE, spec, GCMParameterSpec(128, buf, 0, 12))
            val pcm = try { cipher.doFinal(buf, 12, len - 12) } catch (e: Exception) { break } // tampered: stop
            last = counter
            skipping = skip(s.getInputStream().available(), skipping)
            if (skipping) continue
            val u = t.underrunCount
            if (u != dry) { dry = u; t.write(gap, 0, gap.size) } // it ran dry (a pause): a little headroom again
            if (t.write(pcm, 0, pcm.size) < 0) break
        }
    }

    fun stop() {
        running = false
        close()
    }

    private fun close() {
        running = false
        try { server?.close() } catch (e: Exception) {}
        try { socket?.close() } catch (e: Exception) {}
        val t = synchronized(this) { track.also { track = null } }
        try { t?.pause(); t?.flush() } catch (e: Exception) {}
        try { t?.release() } catch (e: Exception) {}
    }
}
