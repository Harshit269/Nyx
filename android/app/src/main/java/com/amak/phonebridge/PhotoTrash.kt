package com.amak.phonebridge

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ContentUris
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import org.json.JSONArray
import org.json.JSONObject

/**
 * Deleting pictures from the laptop's Photos page. The laptop can only ask: Android's own
 * question appears on the phone, and nothing changes until you tap Allow there. Pictures go to
 * the phone's trash, where they can be restored for about 30 days; they're never wiped outright.
 * (Nyx's optional all-files access isn't used for this.)
 */
object PhotoTrash {
    const val MAX = 60
    private const val CHANNEL = "photo_trash"
    private const val WAIT_MS = 120_000L
    private val main by lazy { Handler(Looper.getMainLooper()) }

    /** The picture numbers in the laptop's message; null when anything in it isn't one. */
    fun parse(ids: List<String>): LongArray? {
        if (ids.isEmpty() || ids.size > MAX) return null
        val out = ids.map { s ->
            if (s.length !in 1..19 || !s.all { it in '0'..'9' }) return null
            s.toLongOrNull() ?: return null
        }
        return out.distinct().toLongArray()
    }

    fun ask(ctx: Context, items: JSONArray?, req: String) {
        val ids = parse((0 until (items?.length() ?: 0)).map { items!!.optString(it) })
        if (req.isEmpty() || req.length > 40) return
        if (ids == null) { done(req, false, "Those pictures couldn't be read.", null); return }
        if (Build.VERSION.SDK_INT < 30) { done(req, false, "Deleting from the laptop needs Android 11 or newer.", null); return }
        if (!PhotoShare.allowed(ctx)) { done(req, false, "Photos are off on your phone.", null); return }
        val i = Intent(ctx, TrashActivity::class.java)
            .setAction("trash-$req") // each request keeps its own pictures
            .putExtra("ids", ids).putExtra("req", req)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        main.post {
            val shown = OpenLink.launch(ctx, i)
            if (!shown) notify(ctx, ids.size, req, i)
            LinkService.instance?.send(JSONObject().put("t", "photo_trash_wait").put("req", req).put("notif", !shown))
        }
    }

    fun done(req: String, ok: Boolean, msg: String, ids: LongArray?) {
        val o = JSONObject().put("t", "photo_trash_done").put("req", req).put("ok", ok).put("msg", msg)
        if (ids != null) o.put("ids", JSONArray().also { a -> ids.forEach { a.put(it.toString()) } })
        LinkService.instance?.send(o)
    }

    fun clearNotice(ctx: Context, req: String) {
        try { ctx.getSystemService(NotificationManager::class.java).cancel(CHANNEL, req.hashCode()) } catch (e: Exception) {}
    }

    private fun notify(ctx: Context, n: Int, req: String, i: Intent) {
        try {
            val nm = ctx.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Deleting photos from the laptop", NotificationManager.IMPORTANCE_HIGH))
            val pi = PendingIntent.getActivity(ctx, req.hashCode(), i, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            nm.notify(CHANNEL, req.hashCode(), Notification.Builder(ctx, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle(if (n == 1) "Move a picture to trash?" else "Move $n pictures to trash?")
                .setContentText("Asked from your laptop. Tap to choose.")
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setTimeoutAfter(WAIT_MS)
                .build())
        } catch (e: Exception) {}
    }
}

/** Shows Android's "move to trash?" question for one request, then tells the laptop the answer. */
class TrashActivity : Activity() {
    private var answered = false
    private val req get() = intent.getStringExtra("req").orEmpty()

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        PhotoTrash.clearNotice(this, req)
        if (state != null) return // recreated while Android's question is up: it's still there
        val ids = intent.getLongArrayExtra("ids")
        if (Build.VERSION.SDK_INT < 30 || ids == null || ids.isEmpty() || req.isEmpty()) { finish(); return }
        try {
            val uris: List<Uri> = ids.map { ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, it) }
            val ask = MediaStore.createTrashRequest(contentResolver, uris, true)
            startIntentSenderForResult(ask.intentSender, 1, null, 0, 0, 0)
        } catch (e: Exception) {
            answer(false, "Your phone couldn't move those pictures.")
        }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(code: Int, result: Int, data: Intent?) {
        if (code == 1) answer(result == RESULT_OK, if (result == RESULT_OK) "Moved to the phone's trash." else "Not deleted: cancelled on your phone.")
    }

    private fun answer(ok: Boolean, msg: String) {
        if (answered) return
        answered = true
        PhotoTrash.done(req, ok, msg, if (ok) intent.getLongArrayExtra("ids") else null)
        finish()
    }
}
