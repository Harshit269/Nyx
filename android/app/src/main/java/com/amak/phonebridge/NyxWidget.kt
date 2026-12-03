package com.amak.phonebridge

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.RemoteViews

/**
 * The laptop on your home screen: whether it's linked, Lock, Sleep (or Wake) and Mousepad, and
 * what's playing with its buttons. Its buttons only reach Nyx itself.
 */
class NyxWidget : AppWidgetProvider() {
    companion object {
        private const val ACT = "com.amak.phonebridge.WIDGET"
        private val main by lazy { Handler(Looper.getMainLooper()) }
        private var last = ""

        /** The link or the music changed. Cheap when nothing the widget shows did, or there is none. */
        fun refresh(c: Context, force: Boolean = false) {
            val app = c.applicationContext
            main.post {
                val mgr = AppWidgetManager.getInstance(app) ?: return@post
                val ids = try { mgr.getAppWidgetIds(ComponentName(app, NyxWidget::class.java)) } catch (e: Exception) { null } ?: return@post
                if (ids.isEmpty()) return@post
                val m = LaptopMedia.state
                val key = LinkService.linkKind + "|" + Pairing.current(app)?.second?.optString("name") + "|" + m?.title + "|" + m?.playing + "|" + (LinkService.instance != null)
                if (!force && key == last) return@post
                last = key
                try { mgr.updateAppWidget(ids, build(app)) } catch (e: Exception) {}
            }
        }

        private fun build(c: Context): RemoteViews {
            val v = RemoteViews(c.packageName, R.layout.widget)
            val cur = Pairing.current(c)
            val linked = LinkService.linkKind.isNotEmpty()
            v.setTextViewText(R.id.w_name, cur?.second?.optString("name")?.ifEmpty { null } ?: if (cur == null) "No laptop yet" else "Laptop")
            v.setTextViewText(R.id.w_state, when {
                linked -> "Linked over " + LinkService.linkKind
                LinkService.instance == null -> "Nyx is off"
                else -> "Waiting"
            })
            v.setImageViewResource(R.id.w_sleep, if (linked) R.drawable.ic_moon else R.drawable.ic_sun)
            v.setContentDescription(R.id.w_sleep, if (linked) "Sleep the laptop" else "Wake the laptop")
            val m = LaptopMedia.state
            v.setViewVisibility(R.id.w_music, if (m == null) View.GONE else View.VISIBLE)
            if (m != null) {
                v.setTextViewText(R.id.w_song, listOf(m.title, m.artist).filter { it.isNotEmpty() }.joinToString(" · "))
                v.setImageViewResource(R.id.w_play, if (m.playing) R.drawable.ic_pause else R.drawable.ic_play)
            }
            fun tap(id: Int, what: String) = v.setOnClickPendingIntent(id, PendingIntent.getBroadcast(c, what.hashCode(),
                Intent(ACT).setClass(c, NyxWidget::class.java).putExtra("do", what), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
            tap(R.id.w_lock, "lock")
            tap(R.id.w_sleep, if (linked) "sleep" else "wake")
            tap(R.id.w_prev, "prev"); tap(R.id.w_play, "play_pause"); tap(R.id.w_next, "next")
            fun open(id: Int, cls: Class<*>) = v.setOnClickPendingIntent(id, PendingIntent.getActivity(c, id,
                Intent(c, cls).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE))
            open(R.id.w_pad, TouchpadActivity::class.java)
            open(R.id.w_head, MainActivity::class.java)
            return v
        }
    }

    override fun onUpdate(c: Context, m: AppWidgetManager, ids: IntArray) = refresh(c, force = true)

    override fun onReceive(c: Context, i: Intent) {
        if (i.action != ACT) { super.onReceive(c, i); return }
        val svc = LinkService.instance
        when (val what = i.getStringExtra("do")) {
            "lock", "sleep" -> if (svc?.laptopCommand(what) != true) say(c, "The laptop isn't linked.")
            "prev", "next", "play_pause" -> LaptopMedia.command(what)
            "wake" -> {
                val macs = Pairing.current(c)?.second?.optJSONArray("macs")
                if (macs == null || macs.length() == 0) { say(c, "Link to the laptop once first."); return }
                val bcast = Pairing.current(c)?.second?.optJSONArray("bcast") ?: org.json.JSONArray()
                val done = goAsync()
                Thread { try { WakeOnLan.send(macs, bcast) } catch (e: Exception) {} finally { done.finish() } }.start()
                say(c, "Wake signal sent.")
            }
        }
    }

    private fun say(c: Context, s: String) = android.widget.Toast.makeText(c.applicationContext, s, android.widget.Toast.LENGTH_SHORT).show()
}
