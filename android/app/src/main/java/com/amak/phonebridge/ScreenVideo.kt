package com.amak.phonebridge

import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import java.nio.ByteBuffer

/**
 * The laptop's second screen as video: H.264 pictures go into the phone's own decoder and come
 * out straight onto the screen, each one as soon as it's ready. One thread feeds it (the one
 * reading from the network), another hands finished pictures to the screen.
 */
class ScreenVideo(private val surface: Surface, private val width: Int, private val height: Int) {
    @Volatile private var codec: MediaCodec? = null
    @Volatile private var closed = false
    private var frames = 0L
    private var out: Thread? = null

    /** The size the decoder says it's showing (0 until the first picture). */
    @Volatile var shownW = 0; private set
    @Volatile var shownH = 0; private set
    var onFirstPicture: (() -> Unit)? = null

    companion object {
        /** Each NAL unit in Annex B video: (type, start of its start code, end). */
        fun nals(d: ByteArray): List<Triple<Int, Int, Int>> {
            val starts = ArrayList<Int>()
            var i = 0
            while (i + 3 < d.size) {
                if (d[i].toInt() == 0 && d[i + 1].toInt() == 0 && d[i + 2].toInt() == 1) {
                    starts += if (i > 0 && d[i - 1].toInt() == 0) i - 1 else i
                    i += 3
                } else i++
            }
            return starts.mapIndexed { k, s ->
                val codeLen = if (d[s + 2].toInt() == 1) 3 else 4
                Triple(d[s + codeLen].toInt() and 0x1F, s, if (k + 1 < starts.size) starts[k + 1] else d.size)
            }
        }
    }

    /** One picture of video from the laptop. False when the decoder can't go on. */
    fun push(au: ByteArray): Boolean {
        if (closed) return false
        if (codec == null && !start(au)) return true // no headers yet: wait for a picture that has them
        val c = codec ?: return false
        return try {
            val idx = c.dequeueInputBuffer(1_000_000)
            if (idx < 0) return true // the decoder is behind; the next picture will do
            val buf = c.getInputBuffer(idx) ?: return true
            buf.clear()
            if (au.size > buf.capacity()) { c.queueInputBuffer(idx, 0, 0, 0, 0); return true }
            buf.put(au)
            c.queueInputBuffer(idx, 0, au.size, frames++ * 33_333, 0)
            true
        } catch (e: Exception) { false }
    }

    private fun start(first: ByteArray): Boolean {
        val parts = nals(first)
        val sps = parts.firstOrNull { it.first == 7 } ?: return false
        val pps = parts.firstOrNull { it.first == 8 } ?: return false
        fun bytes(p: Triple<Int, Int, Int>) = ByteBuffer.wrap(first.copyOfRange(p.second, p.third))
        fun format(lowLatency: Boolean) = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height).apply {
            setByteBuffer("csd-0", bytes(sps))
            setByteBuffer("csd-1", bytes(pps))
            if (Build.VERSION.SDK_INT >= 23) setInteger(MediaFormat.KEY_PRIORITY, 0) // real time
            if (lowLatency && Build.VERSION.SDK_INT >= 30) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
        }
        var c: MediaCodec? = null
        for (low in listOf(true, false)) {
            try {
                c = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
                c.configure(format(low), surface, null, 0)
                c.start()
                break
            } catch (e: Exception) {
                try { c?.release() } catch (x: Exception) {}
                c = null
            }
        }
        if (c == null) return false
        codec = c
        out = Thread({ drain(c) }, "screen video").also { it.start() }
        return true
    }

    /** Every finished picture goes to the screen at once: no waiting for a timestamp. */
    private fun drain(c: MediaCodec) {
        val info = MediaCodec.BufferInfo()
        var first = true
        while (!closed) {
            try {
                val idx = c.dequeueOutputBuffer(info, 20_000)
                when {
                    idx >= 0 -> {
                        c.releaseOutputBuffer(idx, true)
                        if (first) { first = false; onFirstPicture?.invoke() }
                    }
                    idx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                        val f = c.outputFormat
                        val w = if (f.containsKey("crop-right")) f.getInteger("crop-right") - f.getInteger("crop-left") + 1 else f.getInteger(MediaFormat.KEY_WIDTH)
                        val h = if (f.containsKey("crop-bottom")) f.getInteger("crop-bottom") - f.getInteger("crop-top") + 1 else f.getInteger(MediaFormat.KEY_HEIGHT)
                        shownW = w; shownH = h
                    }
                }
            } catch (e: Exception) { if (!closed) break }
        }
    }

    fun close() {
        if (closed) return
        closed = true
        try { out?.join(500) } catch (e: Exception) {}
        val c = codec
        codec = null
        try { c?.stop() } catch (e: Exception) {}
        try { c?.release() } catch (e: Exception) {}
    }
}
