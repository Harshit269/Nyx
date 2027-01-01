package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.display.DisplayManager
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import org.json.JSONObject
import java.net.ServerSocket
import java.net.Socket

/**
 * The phone's screen on the laptop without Android's own screen sharing, which asks "Start?" each time and keeps
 * a red button at the top for as long as it runs. Programs started over USB debugging may see the screen anyway.
 * One of them is here already when calls go to the laptop: [CallHelper]. So it films, and Nyx passes it on. Without
 * the helper, or when it can't, it's Android's way after all ([MirrorService]).
 */
object ScreenWire {
    private const val CHANNEL = "mirror_on"
    const val NOTIF_ID = 4722
    private val main = Handler(Looper.getMainLooper())

    @Volatile private var share: Share? = null
    private var lastId = 0

    val on get() = share != null

    /** False when there's no helper. [cant]: there is one, but it gets no picture on this phone. */
    fun begin(svc: LinkService, key: ByteArray, audioKey: ByteArray?, side: Int, fps: Int, cant: () -> Unit): Boolean {
        if (!CallWire.ready || !seen(svc)) return false
        end(tell = false) // (a laptop that was gone for a moment asks once more)
        val s = synchronized(this) { Share(svc, ++lastId, key, audioKey, side, fps, cant).also { share = it } }
        s.begin()
        return true
    }

    /** Whoever has the phone must see that its screen is shown: with that notification off, it's Android's way. */
    private fun seen(c: Context): Boolean {
        val nm = c.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Screen on the laptop", NotificationManager.IMPORTANCE_LOW))
        return nm.areNotificationsEnabled() && nm.getNotificationChannel(CHANNEL)?.importance != NotificationManager.IMPORTANCE_NONE
    }

    fun end(tell: Boolean) { share?.end(tell) }

    /** The helper has come once more, with what it films ("screen 3") or hears ("sound 3"). */
    internal fun serve(part: String, talk: HelperTalk.Line) {
        val s = share?.takeIf { part.substringAfter(' ') == it.id.toString() } ?: return
        if (part.startsWith("screen")) s.screen(talk) else s.sound(talk)
    }

    /** It can't, or not any more. */
    internal fun trouble(o: JSONObject) {
        android.util.Log.i("Nyx", "screen: the helper says " + o.optString("what"))
        val s = share?.takeIf { it.id == o.optInt("id") } ?: return
        if (o.optBoolean("sound")) s.noSound() else s.broken()
    }

    /** The helper itself has ended. */
    internal fun helperGone() { share?.broken() }

    private class Share(val svc: LinkService, val id: Int, val key: ByteArray, val audioKey: ByteArray?, val side: Int, val fps: Int, val cant: () -> Unit) {
        @Volatile private var over = false
        /** There are pictures. */
        @Volatile private var live = false
        @Volatile private var door: ServerSocket? = null
        @Volatile private var laptop: Socket? = null
        @Volatile private var capture: AudioCapture? = null
        private val heard = Backlog(most = 25, keep = 3)
        private var size = 0 to 0
        private var awake: PowerManager.WakeLock? = null
        private var wifi: WifiManager.WifiLock? = null
        private val slow = Runnable { if (!live) broken() }
        private val displays = svc.getSystemService(DisplayManager::class.java)
        private val turns = object : DisplayManager.DisplayListener {
            override fun onDisplayAdded(id: Int) {}
            override fun onDisplayRemoved(id: Int) {}
            override fun onDisplayChanged(id: Int) { if (id == android.view.Display.DEFAULT_DISPLAY) film() }
        }
        /** The phone's power button: a dark screen shows nothing, and clicks from the laptop don't wake it. */
        private val dark = object : BroadcastReceiver() {
            override fun onReceive(c: Context, i: Intent) {
                if (end(tell = false)) svc.send(JSONObject().put("t", "mirror_stop").put("why", "locked"))
            }
        }

        fun begin() {
            film()
            displays.registerDisplayListener(turns, main)
            main.postDelayed(slow, 5000)
        }

        /** Tells the helper how big the screen is: at the start, and when the phone turns. */
        private fun film() {
            val now = MirrorService.real(svc).let { it.widthPixels to it.heightPixels }
            if (over || now == size) return
            size = now
            CallWire.tell(HelperTalk.SCREEN, JSONObject().put("id", id).put("w", now.first).put("h", now.second).put("side", side).put("fps", fps).toString().toByteArray())
        }

        fun screen(talk: HelperTalk.Line) {
            try {
                val first = talk.read() ?: return // so there is a picture
                val d = ServerSocket(0)
                synchronized(this) { if (over) { d.close(); return }; live = true; door = d; started() }
                d.soTimeout = 15_000
                val control = ControlService.instance != null || ControlSwitch.canToggle(svc)
                svc.send(JSONObject().put("t", "mirror_ready").put("port", d.localPort).put("control", control).put("codec", "h264"))
                if (!control) MirrorService.offerControl(svc)
                val s = d.accept()
                synchronized(this) { if (over) { s.close(); return }; laptop = s }
                d.close()
                s.tcpNoDelay = true
                s.sendBufferSize = MirrorService.SEND_BUFFER
                val out = s.getOutputStream()
                val seal = SealedOut(key)
                var p: HelperTalk.Piece? = first
                while (p != null && !over) {
                    out.write(seal.seal(p.data)) // (a slow Wi-Fi holds this up, and that the helper, which then films less)
                    p = talk.read()
                }
            } catch (e: Exception) {
            } finally { broken() }
        }

        private fun started() {
            MirrorService.waiting = false // the phone's own "Show screen" was waiting for a question: there is none
            ControlSwitch.set(svc, true) // laptop control only for as long as this mirror runs
            wifi = WifiAwake.take(svc, "nyx:mirror")
            try {
                @Suppress("DEPRECATION")
                awake = svc.getSystemService(PowerManager::class.java).newWakeLock(PowerManager.SCREEN_DIM_WAKE_LOCK, "nyx:mirror").also { it.acquire(4 * 60 * 60 * 1000L) }
            } catch (e: Exception) {}
            val off = IntentFilter(Intent.ACTION_SCREEN_OFF)
            if (Build.VERSION.SDK_INT >= 33) svc.registerReceiver(dark, off, Context.RECEIVER_NOT_EXPORTED) else svc.registerReceiver(dark, off)
            show()
            if (audioKey == null) return
            capture = AudioCapture(svc, audioKey, null, object : AudioCapture.Shared {
                override fun next() = heard.take(100)
                override fun here(on: Boolean) { CallWire.tell(HelperTalk.SCREEN_SOUND, byteArrayOf(if (on) 1 else 0)) }
            }) { svc.send(JSONObject().put("t", "audio_stop")) }.also { it.start() }
        }

        fun sound(talk: HelperTalk.Line) { while (!over) heard.add((talk.read() ?: return).data) }

        fun noSound() {
            val c = capture ?: return
            capture = null
            c.stop()
            svc.send(JSONObject().put("t", "audio_stop"))
        }

        /** Whoever has the phone sees that its screen is shown, and can end it. (No chip at the top: that's what this is about.) */
        private fun show() {
            val nm = svc.getSystemService(NotificationManager::class.java)
            val stop = PendingIntent.getService(svc, 47, Intent(svc, MirrorService::class.java).setAction(MirrorService.ACTION_STOP),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            try {
                nm.notify(NOTIF_ID, Notification.Builder(svc, CHANNEL)
                    .setSmallIcon(R.drawable.ic_stat_nyx)
                    .setContentTitle("Your screen is on the laptop")
                    .setContentText("Nyx is showing this screen on your laptop. Tap Stop to end it.")
                    .setOngoing(true)
                    .addAction(Notification.Action.Builder(null, "Stop", stop).build()).build())
            } catch (e: Exception) {}
        }

        /** No more pictures: the end, or Android's way if there never were any. */
        fun broken() {
            val never = !live
            if (end(tell = !never) && never) main.post(cant)
        }

        /** False when it had ended already. */
        fun end(tell: Boolean): Boolean {
            synchronized(this) { if (over) return false; over = true }
            main.removeCallbacks(slow)
            displays.unregisterDisplayListener(turns)
            capture?.stop()
            CallWire.tell(HelperTalk.SCREEN)
            try { door?.close() } catch (e: Exception) {}
            try { laptop?.close() } catch (e: Exception) {}
            WifiAwake.give(wifi)
            try { awake?.let { if (it.isHeld) it.release() } } catch (e: Exception) {}
            synchronized(ScreenWire) { if (share === this) share = null }
            if (live) {
                ControlSwitch.set(svc, false) // and off again, so payment apps work
                try { svc.unregisterReceiver(dark) } catch (e: Exception) {}
                try { svc.getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
            }
            if (tell) svc.send(JSONObject().put("t", "mirror_stop").put("why", ""))
            return true
        }
    }
}
