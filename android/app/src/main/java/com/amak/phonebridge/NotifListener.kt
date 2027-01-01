package com.amak.phonebridge

import android.app.Notification
import android.content.ComponentName
import android.content.Context
import android.provider.Settings
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import org.json.JSONObject

class NotifListener : NotificationListenerService() {

    companion object {
        @Volatile
        var instance: NotifListener? = null

        /** Whether notification access is switched on for Nyx (exact component match). */
        fun hasAccess(c: Context): Boolean {
            val mine = ComponentName(c, NotifListener::class.java)
            val s = Settings.Secure.getString(c.contentResolver, "enabled_notification_listeners") ?: ""
            return s.split(':').any { ComponentName.unflattenFromString(it) == mine }
        }

        /**
         * Access is on but Android hasn't bound the listener (happens after an app update):
         * ask it to bind again so notifications start flowing without a phone restart.
         */
        fun rebindIfNeeded(c: Context) {
            if (instance != null || !hasAccess(c)) return
            val me = ComponentName(c, NotifListener::class.java)
            try { requestRebind(me) } catch (e: Exception) {}
            // requestRebind is meant for a listener that unbound itself: after an OEM kill it often
            // does nothing. Still unbound a few seconds on? Switch the component off and on again,
            // which makes Android bind it afresh (access stays on).
            android.os.Handler(android.os.Looper.getMainLooper()).postDelayed({
                if (instance == null && hasAccess(c)) try {
                    val pm = c.packageManager
                    pm.setComponentEnabledSetting(me, android.content.pm.PackageManager.COMPONENT_ENABLED_STATE_DISABLED, android.content.pm.PackageManager.DONT_KILL_APP)
                    pm.setComponentEnabledSetting(me, android.content.pm.PackageManager.COMPONENT_ENABLED_STATE_ENABLED, android.content.pm.PackageManager.DONT_KILL_APP)
                } catch (e: Exception) {}
            }, 5000)
        }
    }

    override fun onListenerConnected() {
        instance = this
        // what's already in the shade counts too (after an update or a restart, nothing's lost)
        try { activeNotifications?.forEach { s -> toJson(s)?.let { count(s, it) } } } catch (e: Exception) {}
        // a laptop already linked gets what's in the shade right away
        LinkService.instance?.let { svc -> sendActive(svc); MediaWatch.start(svc) } // media sessions need this access too
    }

    /** Do Not Disturb went on or off: the laptop can go quiet with it (its Focus). */
    override fun onInterruptionFilterChanged(interruptionFilter: Int) {
        LinkService.instance?.send(dnd())
    }

    /** Whether the phone is on Do Not Disturb (any kind: priority only, alarms only, total silence). */
    fun dnd(): JSONObject {
        val f = try { currentInterruptionFilter } catch (e: Exception) { INTERRUPTION_FILTER_UNKNOWN }
        return JSONObject().put("t", "phone_dnd").put("on", f == INTERRUPTION_FILTER_PRIORITY || f == INTERRUPTION_FILTER_ALARMS || f == INTERRUPTION_FILTER_NONE)
    }

    override fun onListenerDisconnected() {
        instance = null
        rebindIfNeeded(applicationContext) // otherwise notifications stay dead until a restart
    }

    /** Everything currently in the notification shade, oldest first, so the laptop list matches the phone. */
    fun sendActive(svc: LinkService) {
        val all = try { activeNotifications } catch (e: Exception) { null } ?: return
        val ids = org.json.JSONArray()
        for (sbn in all.sortedBy { it.postTime }) {
            if (NotifApps.isMuted(this, sbn.packageName)) continue // switched off on the laptop
            if (WhatsApp.ENABLED && WhatsApp.isWhatsApp(sbn.packageName)) {
                try { WhatsApp.fromNotification(sbn)?.let { svc.send(it) } } catch (e: Exception) {}
            }
            toJson(sbn)?.let { svc.send(it.put("old", true)); ids.put(sbn.key) }
        }
        // the full list, so the laptop can drop anything that left the shade while it was away
        svc.send(JSONObject().put("t", "notif_sync").put("ids", ids))
        svc.send(TodayCount.json(svc))
        svc.send(dnd())
    }

    /** The apps with a notification up right now (name by package), for the laptop's app list. */
    fun activeApps(): Map<String, String> {
        val out = HashMap<String, String>()
        try {
            for (sbn in activeNotifications ?: emptyArray()) {
                if (sbn.packageName == packageName || sbn.packageName in out) continue
                out[sbn.packageName] = try {
                    packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString()
                } catch (e: Exception) { sbn.packageName }
            }
        } catch (e: Exception) {}
        return out
    }

    private fun toJson(sbn: StatusBarNotification): JSONObject? {
        if (sbn.packageName == packageName || sbn.isOngoing) return null
        if (NotifApps.isMuted(this, sbn.packageName)) return null // switched off on the laptop
        val n = sbn.notification ?: return null
        if ((n.flags and Notification.FLAG_GROUP_SUMMARY) != 0) return null
        val ex = n.extras ?: return null
        // a player's controls (Spotify, YouTube): Now playing shows those, and every song would be another one
        if (ex.containsKey(Notification.EXTRA_MEDIA_SESSION) || n.category == Notification.CATEGORY_TRANSPORT) return null
        // a chat (WhatsApp, Telegram, Messages) keeps its unread messages in a list; the plain text is only the newest
        val chat = chatLines(ex) // (all of them, oldest first; the newest)
        val title = (if (chat != null) ex.getCharSequence(Notification.EXTRA_CONVERSATION_TITLE) else null)?.toString()?.takeIf { it.isNotBlank() }
            ?: ex.getCharSequence(Notification.EXTRA_TITLE)?.toString() ?: ""
        val lines = ex.getCharSequenceArray(Notification.EXTRA_TEXT_LINES)?.map { it.toString() } // an inbox: several emails
        // the newest on its own, for pop-ups and short lists; all of it as "full" when there's more
        val full = chat?.first?.takeIf { chat.first != chat.second } ?: lines?.takeIf { it.size > 1 }?.let { NotifText.lines(it) } ?: ""
        val body = chat?.second
            ?: (ex.getCharSequence(Notification.EXTRA_BIG_TEXT) ?: ex.getCharSequence(Notification.EXTRA_TEXT))?.toString()
            ?: full
        if (title.isEmpty() && body.isEmpty()) return null
        val app = try {
            packageManager.getApplicationLabel(
                packageManager.getApplicationInfo(sbn.packageName, 0)
            ).toString()
        } catch (e: Exception) {
            sbn.packageName
        }
        return JSONObject()
            .put("t", "notif")
            .put("canRead", readAction(n) != null)
            .put("id", sbn.key)
            .put("pkg", sbn.packageName)
            .put("app", app)
            .put("title", title)
            .put("text", body)
            .put("full", full)
            .put("time", sbn.postTime)
            // what the laptop needs to be as quiet as the phone: a chat (one person can be kept quiet there),
            // an app that asked for no new sound when it only changes this one, and one without a sound at all
            .put("conv", chat != null)
            .put("once", (n.flags and Notification.FLAG_ONLY_ALERT_ONCE) != 0)
            .put("silent", silent(sbn))
    }

    /**
     * Shown without a sound here: a silent app, or a chat set to Silent. Some apps keep each
     * message silent and let their group's summary make the sound: those aren't silent to you.
     */
    private fun silent(sbn: StatusBarNotification): Boolean = try {
        val r = Ranking()
        fun low(key: String) = currentRanking?.getRanking(key, r) == true && NotifText.silent(r.importance)
        low(sbn.key) && (activeNotifications ?: emptyArray()).none {
            it.packageName == sbn.packageName && it.groupKey == sbn.groupKey && it.key != sbn.key &&
                (it.notification.flags and Notification.FLAG_GROUP_SUMMARY) != 0 && !low(it.key)
        }
    } catch (e: Exception) { false }

    /** A conversation's messages as lines, "Sender: text" in a group; null when it isn't one. */
    private fun chatLines(ex: android.os.Bundle): Pair<String, String>? {
        @Suppress("DEPRECATION")
        val list = ex.getParcelableArray(Notification.EXTRA_MESSAGES) ?: return null
        val group = ex.getBoolean(Notification.EXTRA_IS_GROUP_CONVERSATION, false)
        val msgs = list.mapNotNull { it as? android.os.Bundle }.mapNotNull { b ->
            val text = b.getCharSequence("text")?.toString() ?: return@mapNotNull null
            val who = if (android.os.Build.VERSION.SDK_INT >= 28)
                (if (android.os.Build.VERSION.SDK_INT >= 33) b.getParcelable("sender_person", android.app.Person::class.java)
                 else @Suppress("DEPRECATION") b.getParcelable<android.app.Person>("sender_person"))?.name?.toString()
            else null
            (who ?: b.getCharSequence("sender")?.toString() ?: "") to text
        }
        val all = NotifText.chat(msgs, group).ifEmpty { return null }
        return all to NotifText.chat(msgs.takeLast(1), group)
    }

    /** Counts a real arrival (not a re-post of the same thing); true when it counted. [j]: what toJson made of it. */
    private fun count(sbn: StatusBarNotification, j: JSONObject): Boolean {
        val quiet = (sbn.notification.flags and Notification.FLAG_ONLY_ALERT_ONCE) != 0
        return TodayCount.add(this, sbn.key, j.optString("title") + "\u0000" + j.optString("full").ifEmpty { j.optString("text") }, quiet, sbn.postTime)
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        val j = try { toJson(sbn) } catch (e: Exception) { null }
        // counted even when no laptop is linked, so "today" is the whole day
        try { if (j != null && count(sbn, j)) LinkService.instance?.send(TodayCount.json(this)) } catch (e: Exception) {}
        val svc = LinkService.instance ?: return
        if (NotifApps.isMuted(this, sbn.packageName)) return // switched off on the laptop
        if (WhatsApp.ENABLED && WhatsApp.isWhatsApp(sbn.packageName)) {
            try { WhatsApp.fromNotification(sbn)?.let { svc.send(it) } } catch (e: Exception) {}
        }
        if (j != null) svc.send(j)
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        val svc = LinkService.instance ?: return
        svc.send(JSONObject().put("t", "notif_removed").put("id", sbn.key))
        if (WhatsApp.ENABLED && WhatsApp.isWhatsApp(sbn.packageName)) {
            try { WhatsApp.gone(sbn)?.let { svc.send(it) } } catch (e: Exception) {}
        }
    }

    /**
     * The notification's own "Mark as read" button (WhatsApp, Messages, Gmail… add one).
     * Pressing it marks the message read in that app, which is the only way to do that from
     * outside the app.
     */
    private fun readAction(n: Notification): Notification.Action? =
        n.actions?.firstOrNull { a ->
            (android.os.Build.VERSION.SDK_INT >= 28 && a.semanticAction == Notification.Action.SEMANTIC_ACTION_MARK_AS_READ) ||
                (a.title?.toString()?.lowercase()?.replace(" ", "")?.let { it == "markasread" || it == "markread" } == true)
        }

    /** Presses "Mark as read" on the notification with this key; false when it has none. */
    fun markRead(key: String): Boolean {
        val sbn = try { activeNotifications?.firstOrNull { it.key == key } } catch (e: Exception) { null } ?: return false
        val action = readAction(sbn.notification) ?: return false
        return try { action.actionIntent.send(); true } catch (e: Exception) { false }
    }

    /** Presses Decline on the phone app's own notification for the call that's ringing (Android 12 and newer have one). */
    fun declineCall(): Boolean {
        val phoneApp = getSystemService(android.telecom.TelecomManager::class.java)?.defaultDialerPackage
        val ringing = try { activeNotifications } catch (e: Exception) { null }?.filter { HangUp.isPhoneApp(it.packageName, phoneApp) } ?: return false
        return try { ringing.firstNotNullOfOrNull { declineButton(it.notification) }?.send() != null } catch (e: Exception) { false }
    }

    @Suppress("DEPRECATION", "InlinedApi") // (older ones simply never carry it)
    private fun declineButton(n: Notification): android.app.PendingIntent? = n.extras.getParcelable(Notification.EXTRA_DECLINE_INTENT)

    fun dismiss(key: String) {
        try {
            cancelNotification(key)
        } catch (e: Exception) {
        }
    }
}
