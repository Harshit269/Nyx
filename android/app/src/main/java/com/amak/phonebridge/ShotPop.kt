package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import org.json.JSONObject

/** A screenshot was just taken on the laptop: asks whether to share it. Only a small preview comes with it. */
object ShotPop {
    private const val CHANNEL = "laptop_shots"
    private const val ID = 4207
    const val EXTRA_ID = "shot"
    const val EXTRA_SHARE = "share"

    fun onMessage(c: Context, o: JSONObject) {
        val id = o.optString("id")
        if (!id.matches(Regex("[0-9a-f]{16}"))) return
        if (ShotsActivity.showing()) return // it appears there by itself
        val b = ShotsActivity.decode(o.optString("thumb"), 300_000, 1024) ?: return
        try {
            val nm = c.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Laptop screenshots", NotificationManager.IMPORTANCE_HIGH))
            fun go(share: Boolean, code: Int) = PendingIntent.getActivity(c, code,
                Intent(c, ShotsActivity::class.java).putExtra(EXTRA_ID, id).putExtra(EXTRA_SHARE, share)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            fun base() = Notification.Builder(c, CHANNEL).setSmallIcon(R.drawable.ic_stat_nyx).setContentTitle("Screenshot on your laptop")
            nm.notify(ID, base()
                .setContentText("Share it with someone?")
                .setLargeIcon(b)
                .setStyle(Notification.BigPictureStyle().bigPicture(b).bigLargeIcon(null as Icon?))
                .setContentIntent(go(false, 1))
                .addAction(Notification.Action.Builder(Icon.createWithResource(c, R.drawable.ic_send), "Share", go(true, 2)).build())
                .setVisibility(Notification.VISIBILITY_PRIVATE)
                .setPublicVersion(base().build()) // no picture on a locked screen
                .setCategory(Notification.CATEGORY_EVENT)
                .setAutoCancel(true)
                .setTimeoutAfter(10 * 60_000L)
                .build())
        } catch (e: Exception) {}
    }

    fun clear(c: Context) { try { c.getSystemService(NotificationManager::class.java).cancel(ID) } catch (e: Exception) {} }
}
