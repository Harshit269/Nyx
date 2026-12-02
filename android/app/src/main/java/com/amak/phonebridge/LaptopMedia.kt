package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.drawable.Icon
import android.media.MediaMetadata
import android.media.session.MediaSession
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import android.util.Base64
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
    private val main = Handler(Looper.getMainLooper())

    data class State(val title: String, val artist: String, val app: String, val playing: Boolean,
                     val canNext: Boolean, val canPrev: Boolean, val art: Bitmap?)

    @Volatile var state: State? = null
        private set
    /** The card in Nyx listens here (called on the main thread). */
    var onChange: (() -> Unit)? = null
    private var session: MediaSession? = null

    /** {t:"pc_media", ...} from the laptop. */
    fun update(ctx: Context, o: JSONObject) {
        val app = ctx.applicationContext
        main.post {
            if (!Music.laptopHere(app) || o.optBoolean("none") || o.optString("title").isEmpty()) { clear(app); return@post }
            val keepArt = state?.let { it.title == o.optString("title") && it.artist == o.optString("artist") } == true
            val art = o.optString("art").takeIf { it.isNotEmpty() && it.length < 400_000 }?.let {
                try { val b = Base64.decode(it, Base64.DEFAULT); BitmapFactory.decodeByteArray(b, 0, b.size) } catch (e: Exception) { null }
            } ?: if (keepArt) state?.art else null
            state = State(o.optString("title").take(200), o.optString("artist").take(200), o.optString("app").take(60),
                o.optBoolean("playing"), o.optBoolean("canNext"), o.optBoolean("canPrev"), art)
            show(app)
            onChange?.invoke()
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
        }
    }

    fun command(cmd: String) {
        LinkService.instance?.send(JSONObject().put("t", "pc_media_cmd").put("cmd", cmd))
    }

    private fun show(ctx: Context) {
        val s = state ?: return
        val ms = session ?: MediaSession(ctx, "Nyx laptop").also { m ->
            m.setCallback(object : MediaSession.Callback() {
                override fun onPlay() = command("play")
                override fun onPause() = command("pause")
                override fun onSkipToNext() = command("next")
                override fun onSkipToPrevious() = command("prev")
            })
            session = m
        }
        ms.setMetadata(MediaMetadata.Builder()
            .putString(MediaMetadata.METADATA_KEY_TITLE, s.title)
            .putString(MediaMetadata.METADATA_KEY_ARTIST, s.artist)
            .putString(MediaMetadata.METADATA_KEY_ALBUM, "On your laptop" + if (s.app.isNotEmpty()) " · ${s.app}" else "")
            .apply { s.art?.let { putBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART, it) } }
            .build())
        var actions = PlaybackState.ACTION_PLAY or PlaybackState.ACTION_PAUSE or PlaybackState.ACTION_PLAY_PAUSE
        if (s.canNext) actions = actions or PlaybackState.ACTION_SKIP_TO_NEXT
        if (s.canPrev) actions = actions or PlaybackState.ACTION_SKIP_TO_PREVIOUS
        ms.setPlaybackState(PlaybackState.Builder()
            .setActions(actions)
            .setState(if (s.playing) PlaybackState.STATE_PLAYING else PlaybackState.STATE_PAUSED, PlaybackState.PLAYBACK_POSITION_UNKNOWN, 1f)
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
