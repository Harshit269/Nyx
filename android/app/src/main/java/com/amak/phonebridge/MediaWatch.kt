package com.amak.phonebridge

import android.app.Notification
import android.content.ComponentName
import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.BitmapDrawable
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.AudioPlaybackConfiguration
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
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
    private var heard = listOf<MediaController>() // every app's session: the next to play may be any of them
    private var bare = false // current plays without saying what (YouTube Shorts)
    private var audio: AudioManager? = null
    private val sounds = object : AudioManager.AudioPlaybackCallback() {
        override fun onPlaybackConfigChanged(configs: MutableList<AudioPlaybackConfiguration>?) {
            main.removeCallbacks(soundRunnable)
            // between two Shorts it's quiet for a moment: that isn't the end
            main.postDelayed(soundRunnable, if (bare && !sounding()) 4000 else 300)
        }
    }
    private val soundRunnable = Runnable { pick(); later() }
    private var who: ComponentName? = null
    private var lastSent = ""
    private var lastArtKey = ""
    private var lastArtIcon = false // what went was only the app's icon
    private var iconKey = "" // no picture came for this one, so its icon will do

    /** The laptop's own switch: it doesn't want this phone's music. */
    @Volatile private var laptopWants = true

    /** The laptop doesn't get this phone's music: a switch here or there is off. */
    fun off(c: Context) = !laptopWants || !Music.phoneThere(c)

    /** The laptop just linked, or its switch changed. */
    fun wanted(on: Boolean) { laptopWants = on; resend() }

    private val callback = object : MediaController.Callback() {
        override fun onPlaybackStateChanged(state: PlaybackState?) { pick(); later() } // another app may have started playing
        override fun onMetadataChanged(metadata: MediaMetadata?) { pick(); later() }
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
            audio = ctx.getSystemService(AudioManager::class.java)?.also { it.registerAudioPlaybackCallback(sounds, main) }
            pick()
            later()
        }
    }

    fun stop() {
        main.post {
            listening?.let { try { msm?.removeOnActiveSessionsChangedListener(it) } catch (e: Exception) {} }
            listening = null
            audio?.unregisterAudioPlaybackCallback(sounds)
            audio = null
            main.removeCallbacks(soundRunnable)
            heard.forEach { it.unregisterCallback(callback) }
            heard = emptyList()
            current = null
            bare = false
            lastSent = ""
            lastArtKey = ""
            NowPlaying.phoneSong(null, "")
        }
    }

    /** Sends the current state again (a laptop just linked). */
    fun resend() = main.post { lastSent = ""; lastArtKey = ""; pick(); send() }

    /** Music or a video is sounding, whichever app's. */
    private fun sounding() = try {
        audio?.activePlaybackConfigurations?.any {
            it.audioAttributes.usage == AudioAttributes.USAGE_MEDIA || it.audioAttributes.usage == AudioAttributes.USAGE_UNKNOWN
        } == true
    } catch (e: Exception) { false }

    /** The app that last played, or "". */
    private fun lastPlayed() = try {
        if (Build.VERSION.SDK_INT >= 33) msm?.mediaKeyEventSessionPackageName.orEmpty() else ""
    } catch (e: Exception) { "" }

    /** The session to show. */
    private fun pick() {
        val all = try { who?.let { msm?.getActiveSessions(it) } } catch (e: Exception) { null }
        choose(all)
    }

    private fun choose(list: List<MediaController>?) {
        // Nyx's own player (the laptop's music, shown here) never goes back to the laptop
        val all = list?.filter { it.packageName != "com.amak.phonebridge" }
            .orEmpty()
        if (all.map { it.sessionToken } != heard.map { it.sessionToken }) {
            heard.forEach { it.unregisterCallback(callback) }
            heard = all
            all.forEach { it.registerCallback(callback, main) }
        }
        val (i, untitled) = MediaPick.best(all.map {
            MediaPick.Seen(it.packageName, it.playbackState?.state ?: PlaybackState.STATE_NONE,
                !it.metadata?.getString(MediaMetadata.METADATA_KEY_TITLE).isNullOrEmpty())
        }, lastPlayed(), sounding())
        current = heard.getOrNull(i)
        bare = untitled
    }

    private fun later() {
        main.removeCallbacks(sendRunnable)
        main.postDelayed(sendRunnable, 250) // a skip changes several things at once: send them together
    }

    private val sendRunnable = Runnable { send() }

    private fun send() {
        val svc = LinkService.instance ?: return
        val c = current
        tell(svc, c)
        // Nyx's own Now playing card and player show this phone's music too. After the laptop knows it:
        // the player asks it for this song's lyrics at once
        NowPlaying.phoneSong(if (bare) null else c, c?.let { appName(svc, it.packageName) }.orEmpty())
    }

    private fun tell(svc: LinkService, c: MediaController?) {
        val md = c?.metadata
        val title = if (bare) "" else md?.getString(MediaMetadata.METADATA_KEY_TITLE).orEmpty()
        val o = JSONObject().put("t", "media")
        if (off(svc)) {
            o.put("none", true).put("off", true)
        } else if (c != null && bare) {
            o.put("title", appName(svc, c.packageName)).put("artist", "Playing on your phone").put("album", "")
                .put("app", appName(svc, c.packageName)).put("playing", true)
                .put("canPause", false).put("canNext", false).put("canPrev", false) // it takes no commands either
        } else if (c == null || title.isEmpty()) {
            o.put("none", true)
        } else {
            val st = c.playbackState
            o.put("title", title.take(200))
                .put("artist", artist(md).take(200))
                .put("album", md?.getString(MediaMetadata.METADATA_KEY_ALBUM).orEmpty().take(200))
                .put("app", appName(svc, c.packageName))
                .put("playing", st?.state == PlaybackState.STATE_PLAYING || st?.state == PlaybackState.STATE_BUFFERING)
                .put("canNext", (st?.actions ?: 0L) and PlaybackState.ACTION_SKIP_TO_NEXT != 0L)
                .put("canPrev", (st?.actions ?: 0L) and PlaybackState.ACTION_SKIP_TO_PREVIOUS != 0L)
        }
        // where the song is. It moves by itself: told again only when it jumps
        var anchor = 0L
        if (c != null && o.has("canNext") && !bare) {
            val st = c.playbackState
            val run = st?.state == PlaybackState.STATE_PLAYING && st.playbackSpeed > 0f
            val speed = if (run) st!!.playbackSpeed else 1f
            val since = if (run) ((SystemClock.elapsedRealtime() - st!!.lastPositionUpdateTime) * speed).toLong() else 0L
            val pos = st?.position ?: -1L
            o.put("dur", md?.getLong(MediaMetadata.METADATA_KEY_DURATION) ?: -1L)
                .put("speed", speed.toDouble())
                .put("canSeek", (st?.actions ?: 0L) and PlaybackState.ACTION_SEEK_TO != 0L)
            position = if (pos < 0 || st!!.lastPositionUpdateTime <= 0) -1L else maxOf(0L, pos + since)
            anchor = if (run) (SystemClock.elapsedRealtime() * speed).toLong() - position else position
        } else position = -1L
        val jumped = kotlin.math.abs(anchor - lastAnchor) > 400
        val key = o.toString()
        // the picture only travels when the song changes
        val artKey = if (o.optBoolean("none")) "" else o.optString("app") + "|" + o.optString("title") + "|" + o.optString("artist")
        val changed = artKey != lastArtKey
        // (many players add it a moment after the title: it goes as soon as it's there)
        var cover: String? = null
        var isIcon = false
        if (c != null && artKey.isNotEmpty() && (changed || lastArtIcon || lastArtNone)) {
            if (!bare) cover = art(svc, c, title, artist(md))
            if (cover == null && (changed || lastArtNone) && (bare || iconKey == artKey)) { cover = icon(svc, c.packageName); isIcon = true }
            else if (cover == null && iconKey != artKey && !lookingUp) { // none so far: a moment more, then the icon
                main.removeCallbacks(iconRunnable)
                iconWait = artKey
                main.postDelayed(iconRunnable, 1500)
            }
        }
        if (key == lastSent && cover == null && !jumped) return
        lastAnchor = anchor
        o.put("pos", position)
        lastSent = key
        if (changed) { lastArtNone = true; lastArtIcon = false }
        lastArtKey = artKey
        if (cover != null) {
            o.put("art", cover)
            lastArtNone = false
            lastArtIcon = isIcon
        }
        svc.send(o)
    }

    private var position = -1L
    private var lastAnchor = 0L
    private var lastArtNone = true // nothing went yet for this one
    private var lookingUp = false
    private var iconWait = ""
    private val iconRunnable = Runnable { iconKey = iconWait; send() }

    private fun artist(md: MediaMetadata?) = (md?.getString(MediaMetadata.METADATA_KEY_ARTIST)
        ?: md?.getString(MediaMetadata.METADATA_KEY_ALBUM_ARTIST)).orEmpty()

    /** The player's own picture, its notification's, or (YouTube) the video's. */
    private fun art(ctx: Context, c: MediaController, title: String, artist: String): String? {
        lookingUp = false
        art(c.metadata)?.let { return it }
        inNotification(ctx, c)?.let { return it }
        if (c.packageName != YtCover.PKG || !Music.ytCovers(ctx)) return null
        val seconds = (c.metadata?.getLong(MediaMetadata.METADATA_KEY_DURATION) ?: 0L) / 1000
        val a = YtCover.get(title, artist, seconds) { main.post { send() } }
        lookingUp = a.pending
        return a.picture?.let { jpeg(it) }
    }

    private fun inNotification(ctx: Context, c: MediaController): String? = try {
        NotifListener.instance?.activeNotifications?.firstOrNull { n ->
            n.packageName == c.packageName && n.notification.extras.containsKey(Notification.EXTRA_MEDIA_SESSION)
        }?.notification?.getLargeIcon()?.loadDrawable(ctx)?.let { d ->
            (d as? BitmapDrawable)?.bitmap?.let { jpeg(it) }
        }
    } catch (e: Exception) { null }

    private fun art(md: MediaMetadata?): String? {
        val b: Bitmap = md?.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART)
            ?: md?.getBitmap(MediaMetadata.METADATA_KEY_ART)
            ?: md?.getBitmap(MediaMetadata.METADATA_KEY_DISPLAY_ICON)
            ?: md?.description?.iconBitmap
            ?: return null
        return jpeg(b)
    }

    /** The app's icon, when it shows no picture. */
    private fun icon(ctx: Context, pkg: String): String? = try {
        val d = ctx.packageManager.getApplicationIcon(pkg)
        val b = Bitmap.createBitmap(240, 240, Bitmap.Config.ARGB_8888)
        val cv = Canvas(b)
        cv.drawColor(0xFF1A1A1A.toInt())
        d.setBounds(48, 48, 192, 192)
        d.draw(cv)
        jpeg(b)
    } catch (e: Exception) { null }

    private fun jpeg(b: Bitmap): String? {
        return try {
            // the shorter side: the card crops a wide one
            val scale = minOf(320f / minOf(b.width, b.height), 640f / maxOf(b.width, b.height))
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
    fun command(cmd: String, pos: Long = -1) {
        main.post {
            if (LinkService.instance?.let { off(it) } != false) return@post
            if (bare) return@post
            val t = current?.transportControls ?: return@post
            when (cmd) {
                "play_pause" -> if (current?.playbackState?.state == PlaybackState.STATE_PLAYING) t.pause() else t.play()
                "play" -> t.play()
                "pause" -> t.pause()
                "next" -> t.skipToNext()
                "prev" -> t.skipToPrevious()
                "seek" -> if (pos in 0..86_400_000L) t.seekTo(pos)
            }
        }
    }
}

/** Which of the phone's players to show. */
object MediaPick {
    data class Seen(val pkg: String, val state: Int, val titled: Boolean)

    /**
     * Which one to show, and whether it plays without saying what. Playing ones first; then the app that
     * last played when it's sounding but tells Android nothing; then what that app paused; then Android's order.
     */
    fun best(all: List<Seen>, last: String, sounding: Boolean): Pair<Int, Boolean> {
        fun at(f: (Seen) -> Boolean): Int? = all.indexOfFirst { it.pkg == last && f(it) }.takeIf { it >= 0 }
            ?: all.indexOfFirst(f).takeIf { it >= 0 }
        at { it.state == PlaybackState.STATE_PLAYING && it.titled }?.let { return it to false }
        if (sounding) {
            val i = all.indexOfFirst {
                it.pkg == last && (it.state == PlaybackState.STATE_NONE || it.state == PlaybackState.STATE_STOPPED ||
                    (it.state == PlaybackState.STATE_PLAYING && !it.titled))
            }
            if (i >= 0) return i to true
        }
        return (at { it.titled } ?: if (all.isEmpty()) -1 else 0) to false
    }
}
