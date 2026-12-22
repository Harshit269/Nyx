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
        if (nm.areNotificationsEnabled() && !channelOff) return false
        if (inFront()) return false // Nyx is open: it shows the question itself
        LinkService.instance?.send(JSONObject().put("t", "ask_blocked").put("what", what))
        return true
    }

    private fun inFront(): Boolean = try {
        val me = ActivityManager.RunningAppProcessInfo()
        ActivityManager.getMyMemoryState(me)
        me.importance <= ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND
    } catch (e: Exception) { false }
}
