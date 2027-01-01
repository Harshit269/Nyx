package com.amak.phonebridge

import android.app.ActivityManager
import android.app.NotificationManager
import android.content.Context
import org.json.JSONObject

/**
 * The laptop's mirror, mic and webcam requests are asked on the phone with a notification.
 * With Nyx's notifications switched off (and Nyx not on screen) nobody would ever see the
 * question, and the laptop would wait for an answer that can't come. This tells the laptop why.
 */
object AskCheck {
    /** True (and the laptop is told) when the question on [channel] can't be seen on this phone. */
    fun blocked(c: Context, channel: String, what: String): Boolean {
        val nm = c.getSystemService(NotificationManager::class.java) ?: return false
        val channelOff = try { nm.getNotificationChannel(channel)?.importance == NotificationManager.IMPORTANCE_NONE } catch (e: Exception) { false }
        if (nm.areNotificationsEnabled() && !channelOff) { lockedNow(c, what); return false }
        if (inFront()) return false // Nyx is open: it shows the question itself
        LinkService.instance?.send(JSONObject().put("t", "ask_blocked").put("what", what))
        return true
    }

    /**
     * A locked or dark phone shows the question only after it's unlocked, so the laptop says so
     * now, instead of a minute later "nobody answered". The notification still waits.
     */
    private fun lockedNow(c: Context, what: String) {
        val locked = try {
            c.getSystemService(android.app.KeyguardManager::class.java)?.isKeyguardLocked == true ||
                c.getSystemService(android.os.PowerManager::class.java)?.isInteractive == false
        } catch (e: Exception) { false }
        if (locked) LinkService.instance?.send(JSONObject().put("t", "ask_locked").put("what", what))
    }

    private const val OFFER = "offer"
    private val offers = java.util.concurrent.ConcurrentHashMap<String, Int>()

    /** [start] for the laptop's newest question about [what]. */
    fun newest(what: String, start: android.content.Intent): android.content.Intent =
        start.putExtra(OFFER, offers.merge(what, 1, Int::plus) ?: 1)

    /**
     * Android may hold a question's screen back while Nyx is hidden, and then opens every one it
     * held when you next open Nyx. Only the newest still counts, and only while its [key] does.
     */
    fun stale(i: android.content.Intent, what: String, key: ByteArray?) =
        i.hasExtra(OFFER) && (key == null || i.getIntExtra(OFFER, 0) != offers[what])

    /**
     * With Nyx on screen, opens [screen] straight away instead of asking through a notification
     * (an app in front may open its own screens; only a hidden one has to ask). True if it did.
     */
    fun openIfInFront(c: Context, screen: android.content.Intent): Boolean {
        if (!inFront()) return false
        return try { c.startActivity(screen.addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK)); true } catch (e: Exception) { false }
    }

    private fun inFront(): Boolean = try {
        val me = ActivityManager.RunningAppProcessInfo()
        ActivityManager.getMyMemoryState(me)
        me.importance <= ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND
    } catch (e: Exception) { false }
}
