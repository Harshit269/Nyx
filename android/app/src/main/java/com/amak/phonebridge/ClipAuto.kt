package com.amak.phonebridge

import android.content.Context
import android.content.pm.PackageManager
import android.graphics.PixelFormat
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import kotlin.concurrent.thread

/**
 * Automatic clipboard, phone -> laptop (optional, off unless you set it up).
 *
 * Android 10+ won't let a background app read the clipboard, or even tell it something was
 * copied. Two permissions you give once get around that:
 *  - READ_LOGS (granted from the laptop over USB): Android writes "Denying clipboard access to
 *    com.amak.phonebridge" to its log on every copy. That line is all Nyx looks for.
 *  - Display over other apps: Nyx then shows an invisible 1-pixel window for a moment, which
 *    counts as being in front, reads the clipboard, sends it, and removes the window.
 * Passwords marked sensitive by password managers are still never sent (see ClipShare).
 */
object ClipAuto {
    private const val PREFS = "clip"
    private const val KEY = "auto"
    private val main = Handler(Looper.getMainLooper())

    @Volatile private var proc: Process? = null
    /** Started while Nyx was in front: Android 13+ only allows log access from the app in front. */
    @Volatile private var startedInFront = false
    @Volatile private var lastHit = 0L
    private var window: View? = null

    fun enabled(ctx: Context) = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(KEY, false)

    fun setEnabled(ctx: Context, on: Boolean) {
        ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean(KEY, on).apply()
        if (on) start(ctx, inFront = true) else stop()
    }

    fun canReadLogs(ctx: Context) =
        ctx.checkSelfPermission(android.Manifest.permission.READ_LOGS) == PackageManager.PERMISSION_GRANTED

    fun canOverlay(ctx: Context) = Settings.canDrawOverlays(ctx)

    fun ready(ctx: Context) = enabled(ctx) && canReadLogs(ctx) && canOverlay(ctx)

    val running get() = proc?.isAlive == true

    /**
     * Starts watching for copies. [inFront]: Nyx is the app on screen, so Android 13+ can ask
     * "Allow Nyx to access device logs?" (in the background it would refuse without asking).
     */
    fun start(ctx: Context, inFront: Boolean) {
        val app = ctx.applicationContext
        if (!ready(app)) return
        if (running && (startedInFront || !inFront)) return
        stop()
        startedInFront = inFront
        val me = app.packageName
        thread(name = "nyx-clip-watch", isDaemon = true) {
            var mine: Process? = null
            try {
                // only the clipboard service's error lines, from now on
                val p = Runtime.getRuntime().exec(arrayOf("logcat", "-v", "brief", "-T", "1", "ClipboardService:E", "*:S"))
                mine = p
                proc = p
                p.inputStream.bufferedReader().useLines { lines ->
                    for (line in lines) {
                        if (!line.contains("Denying clipboard access to $me")) continue
                        val now = System.currentTimeMillis()
                        if (now - lastHit < 400) continue // Android logs each copy more than once
                        lastHit = now
                        main.post { grab(app) }
                    }
                }
            } catch (e: Exception) {
            } finally {
                if (proc === mine) proc = null // a newer watcher may have taken over
                try { mine?.destroy() } catch (e: Exception) {}
            }
        }
    }

    fun stop() {
        try { proc?.destroy() } catch (e: Exception) {}
        proc = null
    }

    /** Shows an invisible 1-pixel window just long enough to read the clipboard. Main thread. */
    private fun grab(ctx: Context) {
        if (window != null || !canOverlay(ctx)) return
        val wm = ctx.getSystemService(WindowManager::class.java) ?: return
        val v = object : View(ctx) {
            override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
                super.onWindowFocusChanged(hasWindowFocus)
                if (!hasWindowFocus) return
                ClipShare.sendCurrent(ctx, onlyIfNew = true, copied = true)
                remove(wm)
            }
        }
        val lp = WindowManager.LayoutParams(
            1, 1,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL or WindowManager.LayoutParams.FLAG_ALT_FOCUSABLE_IM,
            PixelFormat.TRANSLUCENT
        )
        lp.gravity = Gravity.TOP or Gravity.START
        try {
            wm.addView(v, lp)
            window = v
            main.postDelayed({ remove(wm) }, 1500) // never linger, focus or not
        } catch (e: Exception) {
            window = null
        }
    }

    private fun remove(wm: WindowManager) {
        val v = window ?: return
        window = null
        try { wm.removeViewImmediate(v) } catch (e: Exception) {}
    }
}
