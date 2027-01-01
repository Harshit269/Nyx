package com.amak.phonebridge

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.content.ComponentName
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Path
import android.provider.Settings
import android.view.accessibility.AccessibilityEvent
import org.json.JSONObject

/**
 * Payment and banking apps (UPI apps, banks) refuse to run while any app on the phone *has* an
 * accessibility service, even one that's switched off. So Nyx's control service doesn't exist
 * (its component is disabled, so Android doesn't list it) except while you mirror. When the
 * laptop has allowed it (WRITE_SECURE_SETTINGS, granted once over USB), Nyx also switches it on
 * and off itself; without that, "Allow laptop control" brings it back for you to switch on.
 */
object ControlSwitch {
    /** Opens Nyx straight into "Allow laptop control" (from the view-only mirror notification). */
    const val EXTRA_ALLOW = "allow_control"

    fun canToggle(c: Context) =
        c.checkSelfPermission("android.permission.WRITE_SECURE_SETTINGS") == PackageManager.PERMISSION_GRANTED

    /**
     * Android's accessibility list, where Nyx shows at the top under Downloaded apps. (Its own
     * switch page can't be opened directly: Android keeps that for system apps.)
     */
    fun openSwitch(c: android.app.Activity) {
        opened = true
        // listed again so it can be switched on; the page opens once Android really lists it
        present(c, true) {
            if (!c.isFinishing) try { c.startActivity(android.content.Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) } catch (e: Exception) {}
        }
    }

    private var opened = false

    /** Back from that page: not switched on after all means not listed either. */
    fun back(c: Context) {
        if (!opened) return
        opened = false
        if (!MirrorService.running && !ControlService.enabled(c)) present(c, false)
    }

    private val main = android.os.Handler(android.os.Looper.getMainLooper())
    private var turn = 0 // the newest on or off: anything an older one still had planned is dropped

    /** Whether Android's own list of accessibility services has ours right now. */
    private fun listed(c: Context): Boolean = try {
        c.getSystemService(android.view.accessibility.AccessibilityManager::class.java).installedAccessibilityServiceList
            .any { it.resolveInfo?.serviceInfo?.let { s -> s.packageName == c.packageName && s.name == ControlService::class.java.name } == true }
    } catch (e: Exception) { false }

    /**
     * Android 14 and older read that list again only when a whole app changes, not when one part of
     * it does: there, a service that was just made to exist stayed unknown (so the laptop's clicks
     * went nowhere) and one just hidden stayed listed (so payment apps still refused to run), until
     * some other app was updated or the phone restarted. An app may mark itself as "enabled" where it
     * was "enabled by default": the same thing, but Android counts it as the app changing.
     */
    private fun nudge(c: Context) {
        try {
            val pm = c.packageManager
            val now = pm.getApplicationEnabledSetting(c.packageName)
            pm.setApplicationEnabledSetting(c.packageName,
                if (now == PackageManager.COMPONENT_ENABLED_STATE_DEFAULT) PackageManager.COMPONENT_ENABLED_STATE_ENABLED
                else PackageManager.COMPONENT_ENABLED_STATE_DEFAULT, PackageManager.DONT_KILL_APP)
        } catch (e: Exception) { android.util.Log.w("Nyx", "control: " + e.javaClass.simpleName) }
    }

    /**
     * Makes the service exist (listed by Android) or not; any app may do this to its own parts.
     * [then] runs once Android's list agrees, or after two seconds if it never does.
     */
    fun present(c: Context, on: Boolean, then: () -> Unit = {}) {
        val app = c.applicationContext
        try {
            app.packageManager.setComponentEnabledSetting(ComponentName(app, ControlService::class.java),
                if (on) PackageManager.COMPONENT_ENABLED_STATE_ENABLED else PackageManager.COMPONENT_ENABLED_STATE_DISABLED,
                PackageManager.DONT_KILL_APP)
        } catch (e: Exception) {}
        main.post {
            val mine = ++turn
            var tries = 0
            main.post(object : Runnable {
                override fun run() {
                    if (mine != turn) return
                    if (listed(app) == on || tries >= 14) { then(); return }
                    if (tries == 3 || tries == 8) nudge(app) // it has had its moment to notice by itself
                    tries++
                    main.postDelayed(this, 150)
                }
            })
        }
    }

    /**
     * On: make it exist, then switch it on as soon as Android lists it.
     * Off: switch it off and make it disappear again. False when Nyx isn't allowed to switch it: then it's
     * your own switch, and it's listed for as long as you have it on (or while you're on its page).
     */
    fun set(c: Context, on: Boolean): Boolean {
        if (!canToggle(c)) { present(c, ControlService.enabled(c) || opened); return false }
        if (on) {
            val app = c.applicationContext
            present(c, true) {
                // marked on but not running: writing the same thing again changes nothing for Android,
                // so it goes off first
                if (ControlService.instance == null && ControlService.enabled(app)) {
                    write(app, false)
                    val mine = turn
                    main.postDelayed({ if (mine == turn) write(app, true) }, 400)
                } else write(app, true)
            }
            return true
        }
        val ok = write(c, false)
        present(c, false)
        return ok
    }

    private fun write(c: Context, on: Boolean): Boolean {
        if (!canToggle(c)) return false
        return try {
            val cr = c.contentResolver
            val me = ComponentName(c, ControlService::class.java)
            val list = (Settings.Secure.getString(cr, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES) ?: "")
                .split(':').filter { it.isNotBlank() }.toMutableList()
            list.removeAll { ComponentName.unflattenFromString(it) == me }
            if (on) list.add(me.flattenToString())
            Settings.Secure.putString(cr, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES, list.joinToString(":"))
            if (on) Settings.Secure.putInt(cr, Settings.Secure.ACCESSIBILITY_ENABLED, 1)
            true
        } catch (e: Exception) { false }
    }
}

/**
 * Lets the laptop press things on the phone while its screen is mirrored: tap, long-press,
 * swipe, and Back / Home / Recents. Android only allows this through an accessibility service
 * you switch on yourself (Settings > Accessibility > Nyx). Nyx reads nothing on screen with it,
 * and ignores every command unless you're sharing the screen with the laptop right now.
 */
class ControlService : AccessibilityService() {

    companion object {
        @Volatile var instance: ControlService? = null
            private set

        /** Whether it's switched on in Settings (even if Android hasn't started it yet). */
        fun enabled(c: Context): Boolean {
            val list = Settings.Secure.getString(c.contentResolver, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES) ?: return false
            return list.split(':').any { it.endsWith("/" + ControlService::class.java.name) || it.endsWith("/.ControlService") }
        }
    }

    override fun onServiceConnected() {
        // switched on with no mirror running (by hand, or left over): off again right away, so
        // payment and bank apps keep working. Nyx turns it back on by itself when you mirror.
        if (!MirrorService.running && ControlSwitch.canToggle(this)) {
            disableSelf()
            ControlSwitch.present(this, false)
            return
        }
        instance = this
        // switched on while mirroring (from the prompt, or by Nyx itself): the laptop's window starts taking clicks
        if (MirrorService.running) LinkService.instance?.send(JSONObject().put("t", "mirror_control_on"))
    }
    override fun onDestroy() { instance = null; super.onDestroy() }
    override fun onAccessibilityEvent(event: AccessibilityEvent?) {}
    override fun onInterrupt() {}

    /** One command from the laptop: x and y run 0..1 across the screen. */
    fun act(c: JSONObject) {
        if (!MirrorService.running) return // only while you're sharing the screen
        @Suppress("DEPRECATION")
        val m = android.util.DisplayMetrics().also { (getSystemService(Context.WINDOW_SERVICE) as android.view.WindowManager).defaultDisplay.getRealMetrics(it) }
        fun px(k: String) = (c.optDouble(k, 0.5).coerceIn(0.0, 1.0) * m.widthPixels).toFloat()
        fun py(k: String) = (c.optDouble(k, 0.5).coerceIn(0.0, 1.0) * m.heightPixels).toFloat()
        when (c.optString("a")) {
            "tap" -> stroke(Path().apply { moveTo(px("x"), py("y")) }, 40)
            "long" -> stroke(Path().apply { moveTo(px("x"), py("y")) }, 650)
            "swipe" -> stroke(Path().apply { moveTo(px("x"), py("y")); lineTo(px("x2"), py("y2")) },
                c.optLong("ms", 250).coerceIn(40, 2000))
            "back" -> performGlobalAction(GLOBAL_ACTION_BACK)
            "home" -> performGlobalAction(GLOBAL_ACTION_HOME)
            "recents" -> performGlobalAction(GLOBAL_ACTION_RECENTS)
        }
    }

    private fun stroke(p: Path, ms: Long) {
        val g = GestureDescription.Builder().addStroke(GestureDescription.StrokeDescription(p, 0, ms)).build()
        try { dispatchGesture(g, null, null) } catch (e: Exception) {}
    }
}
