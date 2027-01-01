package com.amak.phonebridge

import android.Manifest
import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import org.json.JSONObject

/**
 * Plays the phone's sound on the laptop. Android's audio capture (Android 10+, after the same
 * "Start sharing?" question as screen sharing) records what apps are playing; Nyx seals 20 ms
 * at a time with AES-256-GCM under a fresh key from the laptop and streams it over Wi-Fi.
 * Apps can opt out of being captured (calls and some streaming apps do).
 */
class AudioShareService : Service() {

    companion object {
        private const val CHANNEL = "phone_audio"
        private const val NOTIF_ID = 4718
        private const val OFFER_ID = 4719
        const val ACTION_STOP = "com.amak.phonebridge.AUDIO_STOP"

        @Volatile private var keyAt = 0L
        /** The laptop's key for one session. An offer nobody took up is forgotten after two minutes. */
        @Volatile var pendingKey: ByteArray? = null
            get() = if (android.os.SystemClock.elapsedRealtime() - keyAt < 120_000) field else null
            set(v) { field = v; keyAt = android.os.SystemClock.elapsedRealtime() }
        @Volatile var waiting = false
        /** Why the laptop won't, when this phone asked it. */
        @Volatile var refusal = ""
        @Volatile var instance: AudioShareService? = null
            private set
        val running get() = instance != null

        fun offer(c: Context, key: ByteArray) {
            pendingKey = key
            if (instance != null || waiting) return
            val app = c.applicationContext
            val nm = app.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Phone audio on laptop", NotificationManager.IMPORTANCE_HIGH))
            val start = AskCheck.newest("audio", Intent(app, AudioStartActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP))
            val pi = PendingIntent.getActivity(app, 48, start, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val n = Notification.Builder(app, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle("Play phone audio on the laptop")
                .setContentText("Tap, then Start.")
                .setContentIntent(pi).setAutoCancel(true).setTimeoutAfter(60_000).build()
            try { nm.notify(OFFER_ID, n) } catch (e: Exception) {}
            MirrorService.popUp(app, start)
            AskCheck.blocked(app, CHANNEL, "audio")
        }

        fun stopFromLaptop() { pendingKey = null; instance?.finish(tell = false) }
        fun cancelOffer(c: Context) { try { c.getSystemService(NotificationManager::class.java).cancel(OFFER_ID) } catch (e: Exception) {} }
    }

    private var projection: MediaProjection? = null
    @Volatile private var streaming = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) { finish(tell = true); return START_NOT_STICKY }
        val stop = PendingIntent.getService(this, 49, Intent(this, AudioShareService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Phone audio on laptop", NotificationManager.IMPORTANCE_HIGH))
        val b = Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_nyx)
            .setContentTitle("Your phone's sound plays on the laptop")
            .setContentText("Music and videos from this phone come out of your laptop. Tap Stop to end it.")
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, "Stop", stop).build())
        val n = Live.dress(this, b, Live.SHARE, "Sound").build()
        try {
            if (Build.VERSION.SDK_INT >= 29) startForeground(NOTIF_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)
            else startForeground(NOTIF_ID, n)
        } catch (e: Exception) { stopSelf(); return START_NOT_STICKY }
        // already playing: a second "Start" (two requests were answered) must not end this one
        if (instance != null) return START_NOT_STICKY

        val code = intent?.getIntExtra("code", 0) ?: 0
        val data: Intent? = if (Build.VERSION.SDK_INT >= 33) intent?.getParcelableExtra("data", Intent::class.java)
                            else @Suppress("DEPRECATION") intent?.getParcelableExtra("data")
        val key = pendingKey
        if (Build.VERSION.SDK_INT < 29 || code != Activity.RESULT_OK || data == null || key == null) { finish(tell = false); return START_NOT_STICKY }
        pendingKey = null
        instance = this
        // Android throws when the permission was withdrawn in the meantime
        val mp = (try { getSystemService(MediaProjectionManager::class.java).getMediaProjection(code, data) } catch (e: Exception) { null })
            ?: run { finish(tell = false); return START_NOT_STICKY }
        projection = mp
        mp.registerCallback(object : MediaProjection.Callback() { override fun onStop() { finish(tell = true) } }, Handler(mainLooper))
        streaming = true
        try { capture = AudioCapture(this, key, mp) { finish(tell = true) }.also { it.start() } } catch (e: Exception) { finish(tell = true) }
        return START_NOT_STICKY
    }

    private var capture: AudioCapture? = null

    fun finish(tell: Boolean) {
        val was = streaming
        streaming = false
        try { capture?.stop() } catch (e: Exception) {}
        capture = null
        try { projection?.stop() } catch (e: Exception) {}
        projection = null
        if (tell && was) LinkService.instance?.send(JSONObject().put("t", "audio_stop"))
        instance = null
        try { stopForeground(STOP_FOREGROUND_REMOVE) } catch (e: Exception) {}
        stopSelf()
    }

    override fun onDestroy() {
        if (streaming) finish(tell = true)
        instance = null
        super.onDestroy()
    }
}

/** Asks for the microphone permission (Android requires it to capture app sound) and the sharing question. */
class AudioStartActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState != null) return // Android's question is already up: its answer comes here
        if (AskCheck.stale(intent, "audio", AudioShareService.pendingKey)) { finish(); return }
        AudioShareService.cancelOffer(this)
        if (Build.VERSION.SDK_INT < 29) {
            android.widget.Toast.makeText(this, "Needs Android 10 or newer.", android.widget.Toast.LENGTH_LONG).show()
            finish(); return
        }
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), 7)
            return
        }
        next()
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) next()
        else {
            android.widget.Toast.makeText(this, "Android needs the microphone permission to pass app sound to the laptop.", android.widget.Toast.LENGTH_LONG).show()
            AudioShareService.pendingKey = null
            LinkService.instance?.send(JSONObject().put("t", "audio_stop")) // the laptop needn't wait for it
            finish()
        }
    }

    private fun next() {
        if (AudioShareService.pendingKey != null) { ask(); return }
        if (LinkService.instance == null || !LinkService.onNetwork) {
            android.widget.Toast.makeText(this, "Link the laptop over Wi-Fi first.", android.widget.Toast.LENGTH_LONG).show()
            finish(); return
        }
        AudioShareService.waiting = true
        AudioShareService.refusal = ""
        LinkService.instance?.send(JSONObject().put("t", "audio_request"))
        val started = System.currentTimeMillis()
        wait = object : Runnable {
            override fun run() {
                when {
                    AudioShareService.pendingKey != null -> { waited(); ask() }
                    AudioShareService.refusal.isNotEmpty() -> {
                        waited()
                        android.widget.Toast.makeText(this@AudioStartActivity, AudioShareService.refusal, android.widget.Toast.LENGTH_LONG).show()
                        finish()
                    }
                    System.currentTimeMillis() - started > 6000 -> {
                        waited()
                        android.widget.Toast.makeText(this@AudioStartActivity, "The laptop didn't answer. Open Nyx on the laptop.", android.widget.Toast.LENGTH_LONG).show()
                        finish()
                    }
                    else -> main.postDelayed(this, 100)
                }
            }
        }.also { main.post(it) }
    }

    private val main = Handler(Looper.getMainLooper())
    private var wait: Runnable? = null // looks for the laptop's key, while this (empty) screen is up

    /** The key is here, it took too long, or you left. */
    private fun waited() {
        main.removeCallbacks(wait ?: return)
        wait = null
        AudioShareService.waiting = false
    }

    /** Back or Home while waiting: a late answer is then an offer like any other, with its own question. */
    override fun onPause() {
        super.onPause()
        if (wait != null) { waited(); finish() }
    }

    private fun ask() {
        @Suppress("DEPRECATION")
        startActivityForResult(MirrorService.captureIntent(this), 1)
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        @Suppress("DEPRECATION")
        super.onActivityResult(requestCode, resultCode, data)
        if (AudioShareService.running) { finish(); return } // an extra question from a second request: the sound already plays
        if (resultCode == RESULT_OK && data != null)
            startForegroundService(Intent(this, AudioShareService::class.java).putExtra("code", resultCode).putExtra("data", data))
        else {
            AudioShareService.pendingKey = null
            LinkService.instance?.send(JSONObject().put("t", "audio_stop"))
        }
        finish()
    }
}
