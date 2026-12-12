package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.drawable.Icon
import android.media.MediaMetadata
import android.media.session.MediaSession
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import org.json.JSONObject

/**
 * What's playing on the laptop, on the phone: a card in Nyx and Android's own media controls
 * (the player in the notification shade and on the lock screen), with play/pause and skip that
 * go back to the laptop. Nothing plays on the phone; it's only the remote control.
 */
object LaptopMedia {
    private const val CHANNEL = "laptop_music"
    private const val NOTIF_ID = 0x4E59
    private const val ACTION = "com.amak.phonebridge.LAPTOP_MEDIA"
    private val main by lazy { Handler(Looper.getMainLooper()) }

    data class State(val title: String, val artist: String, val app: String, val playing: Boolean,
                     val canNext: Boolean, val canPrev: Boolean, val art: Bitmap?,
                     /** Milliseconds; 0 when the app on the laptop doesn't say how long it is. */
                     val length: Long = 0, val pos: Long = 0, val at: Long = 0, val canSeek: Boolean = false) {
        /** Where the song is now: where it was, and the time since. */
        fun now(clock: Long = android.os.SystemClock.elapsedRealtime()): Long =
            if (length <= 0) 0 else (pos + if (playing) clock - at else 0).coerceIn(0, length)
    }

    @Volatile var state: State? = null
        private set
    /** The card in Nyx listens here (called on the main thread). */
    var onChange: (() -> Unit)? = null
    /** The full-screen player does too. */
    var onPlayer: (() -> Unit)? = null
    private var session: MediaSession? = null

    /** {t:"pc_media", ...} from the laptop. */
    fun update(ctx: Context, o: JSONObject) {
        val app = ctx.applicationContext
        main.post {
            if (!Music.laptopHere(app) || o.optBoolean("none") || o.optString("title").isEmpty()) { clear(app); return@post }
            val was = state
            val keepArt = state?.let { it.title == o.optString("title") && it.artist == o.optString("artist") } == true
            val art = o.optString("art").takeIf { it.isNotEmpty() && it.length < 400_000 }?.let { ShotsActivity.decode(it, 400_000, 1024) } ?: if (keepArt) state?.art else null
            state = State(o.optString("title").take(200), o.optString("artist").take(200), o.optString("app").take(60),
                o.optBoolean("playing"), o.optBoolean("canNext"), o.optBoolean("canPrev"), art,
                o.optLong("dur").coerceIn(0, 86_400_000),
                if (o.has("pos")) o.optLong("pos").coerceIn(0, 86_400_000) else if (keepArt) was?.now() ?: 0 else 0,
                android.os.SystemClock.elapsedRealtime(), o.optBoolean("canSeek"))
            show(app)
            onChange?.invoke()
            onPlayer?.invoke()
            NyxWidget.refresh(app)
        }
    }

    /** The link ended, or nothing plays on the laptop any more. */
    fun clear(ctx: Context) {
        main.post {
            state = null
            session?.let { it.isActive = false; it.release() }
            session = null
            try { ctx.getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
            onChange?.invoke()
            onPlayer?.invoke()
            NyxWidget.refresh(ctx)
        }
    }

    fun command(cmd: String) {
        LinkService.instance?.send(JSONObject().put("t", "pc_media_cmd").put("cmd", cmd))
    }

    /** Goes there at once here; the laptop says if it ended up somewhere else. */
    fun seek(ms: Long) {
        val s = state ?: return
        LinkService.instance?.send(JSONObject().put("t", "pc_media_cmd").put("cmd", "seek").put("pos", ms))
        state = s.copy(pos = ms.coerceIn(0, s.length), at = android.os.SystemClock.elapsedRealtime())
    }

    private fun show(ctx: Context) {
        val s = state ?: return
        val ms = session ?: MediaSession(ctx, "Nyx laptop").also { m ->
            m.setCallback(object : MediaSession.Callback() {
                override fun onPlay() = command("play")
                override fun onPause() = command("pause")
                override fun onSkipToNext() = command("next")
                override fun onSkipToPrevious() = command("prev")
                override fun onSeekTo(pos: Long) { seek(pos); show(ctx) }
            })
            session = m
        }
        ms.setMetadata(MediaMetadata.Builder()
            .putString(MediaMetadata.METADATA_KEY_TITLE, s.title)
            .putString(MediaMetadata.METADATA_KEY_ARTIST, s.artist)
            .putString(MediaMetadata.METADATA_KEY_ALBUM, "On your laptop" + if (s.app.isNotEmpty()) " · ${s.app}" else "")
            .apply { if (s.length > 0) putLong(MediaMetadata.METADATA_KEY_DURATION, s.length) }
            .apply { s.art?.let { putBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART, it) } }
            .build())
        var actions = PlaybackState.ACTION_PLAY or PlaybackState.ACTION_PAUSE or PlaybackState.ACTION_PLAY_PAUSE
        if (s.canNext) actions = actions or PlaybackState.ACTION_SKIP_TO_NEXT
        if (s.canPrev) actions = actions or PlaybackState.ACTION_SKIP_TO_PREVIOUS
        if (s.canSeek) actions = actions or PlaybackState.ACTION_SEEK_TO
        ms.setPlaybackState(PlaybackState.Builder()
            .setActions(actions)
            .setState(if (s.playing) PlaybackState.STATE_PLAYING else PlaybackState.STATE_PAUSED,
                if (s.length > 0) s.now() else PlaybackState.PLAYBACK_POSITION_UNKNOWN, 1f)
            .build())
        ms.isActive = true

        try {
            val nm = ctx.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Laptop music", NotificationManager.IMPORTANCE_LOW))
            val open = PendingIntent.getActivity(ctx, 0, Intent(ctx, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
            val b = Notification.Builder(ctx, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle(s.title)
                .setContentText(listOf(s.artist, "on your laptop").filter { it.isNotEmpty() }.joinToString(" · "))
                .setContentIntent(open)
                .setOnlyAlertOnce(true)
                .setVisibility(Notification.VISIBILITY_PUBLIC)
                .setOngoing(s.playing)
            s.art?.let { b.setLargeIcon(it) }
            val shown = ArrayList<Int>()
            fun add(icon: Int, title: String, cmd: String) {
                val pi = PendingIntent.getBroadcast(ctx, cmd.hashCode(),
                    Intent(ACTION).setClass(ctx, Receiver::class.java).putExtra("cmd", cmd), PendingIntent.FLAG_IMMUTABLE)
                b.addAction(Notification.Action.Builder(Icon.createWithResource(ctx, icon), title, pi).build())
                shown.add(shown.size)
            }
            if (s.canPrev) add(android.R.drawable.ic_media_previous, "Previous", "prev")
            add(if (s.playing) android.R.drawable.ic_media_pause else android.R.drawable.ic_media_play,
                if (s.playing) "Pause" else "Play", "play_pause")
            if (s.canNext) add(android.R.drawable.ic_media_next, "Next", "next")
            b.setStyle(Notification.MediaStyle().setMediaSession(ms.sessionToken).setShowActionsInCompactView(*shown.take(3).toIntArray()))
            nm.notify(NOTIF_ID, b.build())
        } catch (e: Exception) {}
    }

    /** The notification's buttons (Android before 13 uses these; newer ones call the session). */
    class Receiver : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            i.getStringExtra("cmd")?.takeIf { it in setOf("play_pause", "next", "prev") }?.let { command(it) }
        }
    }
}
