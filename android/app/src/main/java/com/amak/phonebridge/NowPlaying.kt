package com.amak.phonebridge

import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.PlaybackState
import android.os.SystemClock

/**
 * What Nyx's Now playing card and the full-screen player show: this phone's own music or the
 * laptop's, whichever is playing (with both, the one that started last; with neither, the one
 * shown already). Buttons, seeking and lyrics go to whichever that is.
 */
object NowPlaying {
    /** This phone's own player now (Spotify, the radio...), null when nothing has a title. */
    @Volatile var phone: LaptopMedia.State? = null
        private set
    @Volatile var fromPhone = false
        private set
    private var controller: MediaController? = null
    private var phoneStarted = 0L
    private var laptopStarted = 0L
    private var phonePaused = 0L
    private var laptopPaused = 0L
    /** How long a song just paused on the card keeps it while the other side plays on. */
    const val LINGER = 60_000L
    private val main by lazy { android.os.Handler(android.os.Looper.getMainLooper()) }
    private val recheck = Runnable { pick() }
    private var lastLaptop: LaptopMedia.State? = null

    /** The song to show, or null for none. */
    val state: LaptopMedia.State? get() = if (fromPhone) phone else LaptopMedia.state

    /** From MediaWatch, on the main thread: the phone's own player now (null: none, or one that says nothing). */
    fun phoneSong(c: MediaController?, app: String) {
        val md = c?.metadata
        val st = c?.playbackState
        val title = md?.getString(MediaMetadata.METADATA_KEY_TITLE).orEmpty()
        val now = if (c == null || md == null || title.isEmpty()) null else {
            val playing = st?.state == PlaybackState.STATE_PLAYING || st?.state == PlaybackState.STATE_BUFFERING
            val length = md.getLong(MediaMetadata.METADATA_KEY_DURATION).coerceIn(0, 86_400_000)
            val clock = SystemClock.elapsedRealtime()
            val since = if (playing && st != null && st.lastPositionUpdateTime > 0) ((clock - st.lastPositionUpdateTime) * st.playbackSpeed).toLong() else 0L
            val pos = ((st?.position ?: 0L).coerceAtLeast(0) + since).let { if (length > 0) it.coerceIn(0, length) else 0L }
            val actions = st?.actions ?: 0L
            val art = try {
                md.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART) ?: md.getBitmap(MediaMetadata.METADATA_KEY_ART)
                    ?: md.getBitmap(MediaMetadata.METADATA_KEY_DISPLAY_ICON)
            } catch (e: Exception) { null }
            LaptopMedia.State(title.take(200), artistOf(md).take(200), app.take(60), playing,
                actions and PlaybackState.ACTION_SKIP_TO_NEXT != 0L, actions and PlaybackState.ACTION_SKIP_TO_PREVIOUS != 0L,
                art, length, pos, clock, actions and PlaybackState.ACTION_SEEK_TO != 0L)
        }
        phoneStarted = started(phone, now, phoneStarted)
        phonePaused = paused(phone, now, phonePaused)
        phone = now
        controller = if (now != null) c else null
        pick()
    }

    /** LaptopMedia's state changed (on the main thread). */
    fun laptopChanged() {
        val now = LaptopMedia.state
        laptopStarted = started(lastLaptop, now, laptopStarted)
        laptopPaused = paused(lastLaptop, now, laptopPaused)
        lastLaptop = now
        pick()
    }

    /** The same artist MediaWatch sends the laptop, so the laptop's lyrics answer matches this song. */
    fun artistOf(md: MediaMetadata?) = (md?.getString(MediaMetadata.METADATA_KEY_ARTIST)
        ?: md?.getString(MediaMetadata.METADATA_KEY_ALBUM_ARTIST)).orEmpty()

    private fun started(was: LaptopMedia.State?, now: LaptopMedia.State?, before: Long): Long {
        if (now == null || !now.playing) return before
        val same = was != null && was.playing && was.title == now.title && was.app == now.app
        return if (same) before else SystemClock.elapsedRealtime()
    }

    private fun paused(was: LaptopMedia.State?, now: LaptopMedia.State?, before: Long): Long =
        if (was?.playing == true && now?.playing != true) SystemClock.elapsedRealtime() else before

    private fun pick() {
        val p = phone; val l = LaptopMedia.state
        val shown = if (state == null) "" else if (fromPhone) "phone" else "laptop"
        fromPhone = choose(p?.let { Side(it.playing, phoneStarted, phonePaused) }, l?.let { Side(it.playing, laptopStarted, laptopPaused) },
            shown, SystemClock.elapsedRealtime())
        // a paused song keeping the card gives way after a while, even with nothing else changing
        main.removeCallbacks(recheck)
        if (p != null && l != null && p.playing != l.playing) main.postDelayed(recheck, LINGER + 1000)
        LaptopMedia.onChange?.invoke()
        LaptopMedia.onPlayer?.invoke()
    }

    /** One side's music: whether it plays, when it last began, and when it last stopped (0: never). */
    internal data class Side(val playing: Boolean, val started: Long, val paused: Long = 0)

    /**
     * True for the phone's music: the one playing; both playing, the one started last; both paused, the
     * one shown. A song just paused on the card stays a while (its play button should bring it back),
     * unless the other side starts something after that pause.
     */
    internal fun choose(phone: Side?, laptop: Side?, shown: String, now: Long): Boolean {
        if (phone == null) return false
        if (laptop == null) return true
        if (phone.playing && laptop.playing) return phone.started >= laptop.started
        if (!phone.playing && !laptop.playing) return if (shown.isNotEmpty()) shown == "phone" else phone.started >= laptop.started
        val play = if (phone.playing) phone else laptop
        val rest = if (phone.playing) laptop else phone
        val pausedName = if (phone.playing) "laptop" else "phone"
        if (shown != pausedName) return phone.playing
        val stays = play.started <= rest.paused && now - rest.paused <= LINGER
        return if (stays) !phone.playing else phone.playing
    }

    fun command(cmd: String) {
        if (!fromPhone) { LaptopMedia.command(cmd); return }
        val t = controller?.transportControls ?: return
        try {
            when (cmd) {
                "play_pause" -> if (phone?.playing == true) t.pause() else t.play()
                "play" -> t.play()
                "pause" -> t.pause()
                "next" -> t.skipToNext()
                "prev" -> t.skipToPrevious()
            }
        } catch (e: Exception) {} // the app went away meanwhile
    }

    fun seek(ms: Long) {
        if (!fromPhone) { LaptopMedia.seek(ms); return }
        val s = phone ?: return
        try { controller?.transportControls?.seekTo(ms) } catch (e: Exception) { return }
        phone = s.copy(pos = ms.coerceIn(0, s.length), at = SystemClock.elapsedRealtime())
    }
}
