package com.amak.phonebridge

import android.app.KeyguardManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.graphics.PixelFormat
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.WindowManager

/**
 * A web link shared on the laptop (Windows' Share > Nyx) opens on the phone.
 *
 * Android stops background apps from opening screens. Apps allowed to draw over other apps
 * may, while one of their windows is showing, so with that permission (the one Auto clipboard
 * uses) and the phone unlocked, Nyx shows an invisible 1×1 window for a moment and opens the
 * link straight away. Otherwise a notification appears: tap it to open the link.
 */
object OpenLink {
    private const val CHANNEL = "links"
    private val main = Handler(Looper.getMainLooper())

    fun fromLaptop(ctx: Context, url: String?) {
        val link = Links.find(url)?.takeIf { it == url?.trim() } ?: return
        val view = Intent(Intent.ACTION_VIEW, Uri.parse(link))
            .addCategory(Intent.CATEGORY_BROWSABLE)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        main.post {
            if (!(canOpenNow(ctx) && openNow(ctx, view))) notify(ctx, link, view)
        }
    }

    /** Opens a screen straight away when Android lets Nyx (see above); false = use a notification. Main thread. */
    fun launch(ctx: Context, i: Intent): Boolean = canOpenNow(ctx) && openNow(ctx, i)

    private fun canOpenNow(ctx: Context): Boolean {
        val pm = ctx.getSystemService(PowerManager::class.java)
        val kg = ctx.getSystemService(KeyguardManager::class.java)
        return Settings.canDrawOverlays(ctx) && pm?.isInteractive == true && kg?.isKeyguardLocked == false
    }

    private fun openNow(ctx: Context, view: Intent): Boolean {
        val wm = ctx.getSystemService(WindowManager::class.java) ?: return false
        val v = View(ctx)
        val lp = WindowManager.LayoutParams(
            1, 1,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE,
            PixelFormat.TRANSLUCENT
        )
        lp.gravity = Gravity.TOP or Gravity.START
        return try {
            wm.addView(v, lp)
            try {
                ctx.startActivity(view)
                true
            } finally {
                main.postDelayed({ try { wm.removeViewImmediate(v) } catch (e: Exception) {} }, 1500)
            }
        } catch (e: Exception) {
            false
        }
    }

    private fun notify(ctx: Context, link: String, view: Intent) {
        try {
            val nm = ctx.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Links from laptop", NotificationManager.IMPORTANCE_HIGH))
            val pi = PendingIntent.getActivity(ctx, link.hashCode(), view,
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            nm.notify(link.hashCode(), Notification.Builder(ctx, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle("Link from your laptop")
                .setContentText(Uri.parse(link).host ?: link)
                .setContentIntent(pi)
                .setAutoCancel(true)
                .build())
        } catch (e: Exception) {}
    }
}
