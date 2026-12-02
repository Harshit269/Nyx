package com.amak.phonebridge

import android.content.ComponentName
import android.content.Context
import android.graphics.Bitmap
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import android.util.Base64
import org.json.JSONObject
import java.io.ByteArrayOutputStream

/**
 * What's playing on the phone (Spotify, YouTube, podcasts...), for the laptop's Now playing
 * card and Windows' media controls, and play/pause/skip from the laptop.
 *
 * Android shows other apps' media sessions only to apps with notification access, which Nyx
 * already has for notifications. Nothing new to allow.
 */
object MediaWatch {
    private val main = Handler(Looper.getMainLooper())
    private var msm: MediaSessionManager? = null
    private var listening: MediaSessionManager.OnActiveSessionsChangedListener? = null
    private var current: MediaController? = null
    private var who: ComponentName? = null
    private var lastSent = ""
    private var lastArtKey = ""

    /** The laptop's own switch: it doesn't want this phone's music. */
    @Volatile private var laptopWants = true

    private fun off(c: Context) = !laptopWants || !Music.phoneThere(c)

    /** The laptop just linked, or its switch changed. */
    fun wanted(on: Boolean) { laptopWants = on; resend() }

    private val callback = object : MediaController.Callback() {
        override fun onPlaybackStateChanged(state: PlaybackState?) { pick(); later() } // another app may have started playing
        override fun onMetadataChanged(metadata: MediaMetadata?) = later()
        override fun onSessionDestroyed() { pick(); later() }
    }

    fun start(ctx: Context) {
        main.post {
            if (listening != null) return@post
            val m = ctx.getSystemService(MediaSessionManager::class.java) ?: return@post
            val who = ComponentName(ctx, NotifListener::class.java)
            val l = MediaSessionManager.OnActiveSessionsChangedListener { list -> choose(list); later() }
            try {
                m.addOnActiveSessionsChangedListener(l, who, main)
            } catch (e: SecurityException) {
                return@post // no notification access yet: nothing to show
            }
            msm = m
            this.who = who
            listening = l
            pick()
            later()
        }
    }

    fun stop() {
        main.post {
            listening?.let { try { msm?.removeOnActiveSessionsChangedListener(it) } catch (e: Exception) {} }
            listening = null
            current?.unregisterCallback(callback)
            current = null
            lastSent = ""
            lastArtKey = ""
        }
    }

    /** Sends the current state again (a laptop just linked). */
    fun resend() = main.post { lastSent = ""; lastArtKey = ""; send() }

    /** The session to show: the one playing, else the first Android lists (the most recent). */
    private fun pick() {
        val all = try { who?.let { msm?.getActiveSessions(it) } } catch (e: Exception) { null }
        choose(all)
    }

    private fun choose(list: List<MediaController>?) {
        // Nyx's own player (the laptop's music, shown here) never goes back to the laptop
        val all = list?.filter { it.packageName != "com.amak.phonebridge" }
        val next = all?.firstOrNull { it.playbackState?.state == PlaybackState.STATE_PLAYING } ?: all?.firstOrNull()
        if (next?.sessionToken == current?.sessionToken) return
        current?.unregisterCallback(callback)
        current = next
        next?.registerCallback(callback, main)
    }

    private fun later() {
        main.removeCallbacks(sendRunnable)
        main.postDelayed(sendRunnable, 250) // a skip changes several things at once: send them together
    }

    private val sendRunnable = Runnable { send() }

    private fun send() {
        val svc = LinkService.instance ?: return
        val c = current
        val md = c?.metadata
        val title = md?.getString(MediaMetadata.METADATA_KEY_TITLE).orEmpty()
        val o = JSONObject().put("t", "media")
        if (off(svc)) {
            o.put("none", true).put("off", true)
        } else if (c == null || title.isEmpty()) {
            o.put("none", true)
        } else {
            val st = c.playbackState
            o.put("title", title.take(200))
                .put("artist", (md?.getString(MediaMetadata.METADATA_KEY_ARTIST)
                    ?: md?.getString(MediaMetadata.METADATA_KEY_ALBUM_ARTIST)).orEmpty().take(200))
                .put("album", md?.getString(MediaMetadata.METADATA_KEY_ALBUM).orEmpty().take(200))
                .put("app", appName(svc, c.packageName))
                .put("playing", st?.state == PlaybackState.STATE_PLAYING || st?.state == PlaybackState.STATE_BUFFERING)
                .put("canNext", (st?.actions ?: 0L) and PlaybackState.ACTION_SKIP_TO_NEXT != 0L)
                .put("canPrev", (st?.actions ?: 0L) and PlaybackState.ACTION_SKIP_TO_PREVIOUS != 0L)
        }
        val key = o.toString()
        // the picture only travels when the song changes
        val artKey = c?.packageName + "|" + title + "|" + o.optString("artist")
        // (many players add it a moment after the title: it goes as soon as it's there)
        var cover: String? = null
        if (c != null && title.isNotEmpty() && !off(svc) && artKey != lastArtKey) cover = art(md)
        if (key == lastSent && cover == null) return
        lastSent = key
        if (cover != null) {
            o.put("art", cover)
            lastArtKey = artKey
        }
        svc.send(o)
    }

    private fun art(md: MediaMetadata?): String? {
        val b: Bitmap = md?.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART)
            ?: md?.getBitmap(MediaMetadata.METADATA_KEY_ART)
            ?: md?.getBitmap(MediaMetadata.METADATA_KEY_DISPLAY_ICON)
            ?: return null
        return try {
            val side = 240
            val scale = side.toFloat() / maxOf(b.width, b.height)
            val small = if (scale < 1f) Bitmap.createScaledBitmap(b, (b.width * scale).toInt().coerceAtLeast(1),
                (b.height * scale).toInt().coerceAtLeast(1), true) else b
            val out = ByteArrayOutputStream()
            small.compress(Bitmap.CompressFormat.JPEG, 82, out)
            Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
        } catch (e: Exception) { null }
    }

    private fun appName(ctx: Context, pkg: String): String = try {
        val pm = ctx.packageManager
        pm.getApplicationLabel(pm.getApplicationInfo(pkg, 0)).toString()
    } catch (e: Exception) { pkg }

    /** play_pause, play, pause, next, prev from the laptop. */
    fun command(cmd: String) {
        main.post {
            if (LinkService.instance?.let { off(it) } != false) return@post
            val t = current?.transportControls ?: return@post
            when (cmd) {
                "play_pause" -> if (current?.playbackState?.state == PlaybackState.STATE_PLAYING) t.pause() else t.play()
                "play" -> t.play()
                "pause" -> t.pause()
                "next" -> t.skipToNext()
                "prev" -> t.skipToPrevious()
            }
        }
    }
}
