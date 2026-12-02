package com.amak.phonebridge

import android.app.Activity
import android.content.Context
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.VibrationEffect
import android.os.Vibrator
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.SeekBar
import android.widget.Switch
import android.widget.TextView
import org.json.JSONObject
import kotlin.math.roundToInt

/**
 * The phone as a game controller, laid out like an Xbox or a PlayStation one. The laptop plugs in a
 * virtual controller while this is open. Works only while "Allow control from the phone" is on there.
 */
class ControllerActivity : Activity() {
    companion object {
        @Volatile private var current: ControllerActivity? = null
        fun refused() = current?.runOnUiThread { current?.off("Phone control is off on the laptop:\nNyx > Settings > Allow control from the phone") }
        fun onMessage(c: JSONObject) { val a = current ?: return; a.runOnUiThread { if (current === a) a.heard(c) } }
        private const val BEAT = 250L
    }

    private val ui = Handler(Looper.getMainLooper())
    private lateinit var P: MainActivity.Palette
    private lateinit var pad: ControllerView
    private lateinit var panel: View
    private lateinit var again: TextView
    private var wifiLock: WifiManager.WifiLock? = null
    private var linkedBy = ""
    private var ready = false
    private var front = false
    private var last = PadDesk.State()
    private var backAt = 0L

    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()
    private fun send(o: JSONObject) { if (LinkService.linkKind.isNotEmpty()) LinkService.instance?.sendPad(o) }

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base)
        val mode = Looks.mode(Looks.get(base), base.resources.configuration.uiMode)
        if (mode != base.resources.configuration.uiMode) applyOverrideConfiguration(Configuration().also { it.uiMode = mode })
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        current = this
        P = MainActivity.Palette((resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (Build.VERSION.SDK_INT >= 28) window.attributes = window.attributes.also {
            it.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
        }
        val root = FrameLayout(this)
        root.setBackgroundColor(P.canvas)
        pad = ControllerView(this, P) { s -> last = s; if (ready) sendState() }
        pad.ps = ControllerPrefs.ps(this)
        pad.size = ControllerPrefs.size(this)
        pad.buzz = ControllerPrefs.buzz(this)
        pad.desk.floating = ControllerPrefs.floating(this)
        pad.desk.slideTriggers = ControllerPrefs.slide(this)
        root.addView(pad, FrameLayout.LayoutParams(-1, -1))
        root.setOnApplyWindowInsetsListener { _, i ->
            if (Build.VERSION.SDK_INT >= 28) {
                val cut = i.displayCutout
                val side = maxOf(cut?.safeInsetLeft ?: 0, cut?.safeInsetRight ?: 0)
                if (pad.paddingLeft != side) { pad.setPadding(side, 0, side, 0); pad.ps = pad.ps }
            }
            i
        }

        // the controller's own two: settings and close, between L3 and R3
        val mid = LinearLayout(this)
        fun small(v: View, name: String, go: () -> Unit) {
            v.contentDescription = name; v.isClickable = true; v.isFocusable = true
            v.setOnClickListener { go() }
            mid.addView(v, LinearLayout.LayoutParams(dp(44), dp(44)))
        }
        small(ImageView(this).apply { setImageResource(R.drawable.ic_sliders); imageTintList = ColorStateList.valueOf(P.text2); setPadding(dp(12), dp(12), dp(12), dp(12)) },
            "Controller settings") { panel.visibility = if (panel.visibility == View.VISIBLE) View.GONE else View.VISIBLE }
        small(label("✕", 16f, P.text2).apply { gravity = Gravity.CENTER }, "Close") { finish() }
        root.addView(mid, FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL).also { it.bottomMargin = dp(6) })

        again = label("Try again", 14f, P.onInk, bold = true)
        again.gravity = Gravity.CENTER
        again.background = shape(P.ink, 20)
        again.isClickable = true
        again.visibility = View.GONE
        again.setOnClickListener { ask() }
        root.addView(again, FrameLayout.LayoutParams(dp(110), dp(40), Gravity.CENTER).also { it.topMargin = dp(88) })

        panel = panel()
        panel.visibility = View.GONE
        root.addView(panel, FrameLayout.LayoutParams(dp(360), -2, Gravity.CENTER))
        setContentView(root)
        hideBars()
    }

    @Suppress("DEPRECATION")
    private fun hideBars() {
        window.decorView.systemUiVisibility = View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY or View.SYSTEM_UI_FLAG_FULLSCREEN or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
            View.SYSTEM_UI_FLAG_LAYOUT_STABLE or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
    }

    override fun onWindowFocusChanged(has: Boolean) { super.onWindowFocusChanged(has); if (has) hideBars() else pad.letGo() }

    override fun onResume() {
        super.onResume()
        front = true
        try {
            @Suppress("DEPRECATION")
            val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
            wifiLock = applicationContext.getSystemService(WifiManager::class.java)
                .createWifiLock(mode, "nyx:controller").also { it.setReferenceCounted(false); it.acquire() }
        } catch (e: Exception) {}
        linkedBy = "?" // ask anew, or say it isn't linked
        beat.run()
    }

    override fun onPause() {
        super.onPause()
        front = false
        ui.removeCallbacks(beat)
        ui.removeCallbacks(old)
        pad.letGo()
        send(JSONObject().put("t", "pad_off"))
        ready = false
        shake(0, 0)
        try { wifiLock?.release() } catch (e: Exception) {}
        wifiLock = null
    }

    override fun onDestroy() {
        if (current === this) current = null
        ui.removeCallbacksAndMessages(null)
        super.onDestroy()
    }

    /** One stray back swipe doesn't end a game. */
    override fun onKeyDown(code: Int, e: KeyEvent): Boolean {
        if (code == KeyEvent.KEYCODE_BACK) {
            if (panel.visibility == View.VISIBLE) { panel.visibility = View.GONE; return true }
            val now = android.os.SystemClock.uptimeMillis()
            if (now - backAt > 2500) { backAt = now; android.widget.Toast.makeText(this, "Back again to leave", android.widget.Toast.LENGTH_SHORT).show(); return true }
        }
        return super.onKeyDown(code, e)
    }

    // ------------------------------------------------------------------ the link

    /** The laptop lets go of everything when it hears nothing for a second; so this, while anything is held. */
    private val beat = object : Runnable {
        override fun run() {
            val kind = LinkService.linkKind
            if (kind != linkedBy) {
                linkedBy = kind
                ready = false
                if (kind.isEmpty()) off("Not linked. Open Nyx and turn Bridge on", retry = false) else ask()
            } else if (ready && last != PadDesk.State()) sendState()
            ui.postDelayed(this, BEAT)
        }
    }

    private fun kind() = if (ControllerPrefs.ps(this) && !ControllerPrefs.asXbox(this)) "ps4" else "xbox"

    private fun ask() {
        if (!front) return
        if (LinkService.linkKind.isEmpty()) { off("Not linked. Open Nyx and turn Bridge on", retry = false); return }
        ready = false
        again.visibility = View.GONE
        pad.note = "Plugging in…"
        ui.removeCallbacks(old)
        ui.postDelayed(old, 8000)
        send(JSONObject().put("t", "pad_on").put("kind", kind()))
    }

    private val old = Runnable { off("No answer. The laptop's Nyx may need an update") }

    fun off(why: String, retry: Boolean = true) {
        ui.removeCallbacks(old)
        ready = false
        shake(0, 0)
        pad.note = why
        again.visibility = if (retry) View.VISIBLE else View.GONE
    }

    private fun heard(c: JSONObject) {
        if (!front) return
        when (c.optString("t")) {
            "pad_rumble" -> if (ready && ControllerPrefs.rumble(this)) shake(c.optInt("l"), c.optInt("s"))
            "pad_state" -> if (!c.optBoolean("on")) off(
                if (c.optString("why") == "driver") "The laptop needs the free controller driver:\nNyx > Settings > Get the controller driver"
                else "The laptop couldn't plug the controller in")
            else {
                ui.removeCallbacks(old)
                ready = true
                again.visibility = View.GONE
                pad.note = linkedBy
                ui.postDelayed({ if (ready) pad.note = "" }, 2500)
                sendState()
            }
        }
    }

    private fun sendState() {
        val s = last
        send(JSONObject().put("t", "pad").put("b", s.b).put("lt", s.lt).put("rt", s.rt)
            .put("lx", s.lx).put("ly", s.ly).put("rx", s.rx).put("ry", s.ry))
    }

    private val vibrator by lazy { @Suppress("DEPRECATION") getSystemService(Vibrator::class.java) }

    /** The game's rumble, until it says otherwise (and never longer than 5 s). */
    private fun shake(large: Int, small: Int) {
        val v = maxOf(large, small * 2 / 3).coerceIn(0, 255)
        try {
            if (v < 8) vibrator?.cancel()
            else vibrator?.vibrate(VibrationEffect.createOneShot(5000, if (vibrator?.hasAmplitudeControl() == true) v else VibrationEffect.DEFAULT_AMPLITUDE))
        } catch (e: Exception) {}
    }

    // ------------------------------------------------------------------ settings

    private fun panel(): View {
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        col.setPadding(dp(18), dp(14), dp(18), dp(14))
        val pick = LinearLayout(this)
        pick.background = shape(P.tile2, 22)
        pick.setPadding(dp(4), dp(4), dp(4), dp(4))
        lateinit var asXbox: Switch
        val tabs = listOf("Xbox", "PlayStation").map { s -> label(s, 14f, P.text2, bold = true).also { it.gravity = Gravity.CENTER; it.isClickable = true; it.isFocusable = true } }
        fun show() {
            val ps = ControllerPrefs.ps(this)
            tabs.forEachIndexed { i, t ->
                val on = (i == 1) == ps
                t.background = if (on) shape(P.ink, 18) else null
                t.setTextColor(if (on) P.onInk else P.text2)
                t.isSelected = on
            }
            asXbox.visibility = if (ps) View.VISIBLE else View.GONE
        }
        tabs.forEachIndexed { i, t ->
            t.setOnClickListener { if (ControllerPrefs.ps(this) != (i == 1)) { ControllerPrefs.setPs(this, i == 1); pad.ps = i == 1; show(); ask() } }
            pick.addView(t, LinearLayout.LayoutParams(0, -1, 1f))
        }
        col.addView(pick, LinearLayout.LayoutParams(-1, dp(44)))
        asXbox = toggle(col, "Show games an Xbox controller", ControllerPrefs.asXbox(this)) { ControllerPrefs.setAsXbox(this, it); ask() }
        toggle(col, "Sticks start where your thumb lands", ControllerPrefs.floating(this)) { ControllerPrefs.setFloating(this, it); pad.desk.floating = it }
        toggle(col, "Slide triggers for a soft press", ControllerPrefs.slide(this)) { ControllerPrefs.setSlide(this, it); pad.desk.slideTriggers = it }
        toggle(col, "Click on each press", ControllerPrefs.buzz(this)) { ControllerPrefs.setBuzz(this, it); pad.buzz = it }
        toggle(col, "Game rumble", ControllerPrefs.rumble(this)) { ControllerPrefs.setRumble(this, it); if (!it) shake(0, 0) }
        col.addView(label("Size", 14f, P.ink), LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(6) })
        val s = SeekBar(this)
        s.max = 35
        s.progress = ((ControllerPrefs.size(this) - 0.8f) * 100).roundToInt()
        s.progressTintList = ColorStateList.valueOf(P.ink)
        s.progressBackgroundTintList = ColorStateList.valueOf(P.text2)
        s.thumbTintList = ColorStateList.valueOf(P.ink)
        s.contentDescription = "Size"
        s.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(b: SeekBar?, v: Int, user: Boolean) { if (user) { ControllerPrefs.setSize(this@ControllerActivity, 0.8f + v / 100f); pad.size = 0.8f + v / 100f } }
            override fun onStartTrackingTouch(b: SeekBar?) {}
            override fun onStopTrackingTouch(b: SeekBar?) {}
        })
        col.addView(s, LinearLayout.LayoutParams(-1, dp(36)))
        val done = label("Done", 14f, P.onInk, bold = true)
        done.gravity = Gravity.CENTER
        done.background = shape(P.ink, 20)
        done.isClickable = true
        done.setOnClickListener { panel.visibility = View.GONE }
        col.addView(done, LinearLayout.LayoutParams(-1, dp(40)).also { it.topMargin = dp(8) })
        show()
        val scroll = ScrollView(this)
        scroll.background = shape(P.tile, 26, P.line)
        scroll.isClickable = true // touches don't reach the controller beneath
        scroll.addView(col)
        return scroll
    }

    private fun toggle(col: LinearLayout, name: String, on: Boolean, set: (Boolean) -> Unit): Switch {
        val sw = Switch(this)
        sw.text = name
        sw.textSize = 14f
        sw.setTextColor(P.ink)
        val states = arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf())
        sw.thumbTintList = ColorStateList(states, intArrayOf(P.onInk, P.ink))
        sw.trackTintList = ColorStateList(states, intArrayOf(P.ink, P.line))
        sw.isChecked = on
        sw.setOnCheckedChangeListener { _, v -> set(v) }
        col.addView(sw, LinearLayout.LayoutParams(-1, dp(40)))
        return sw
    }

    private fun label(s: String, size: Float, color: Int, bold: Boolean = false) = TextView(this).apply {
        text = s; textSize = size; setTextColor(color)
        typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
    }

    private fun shape(color: Int, r: Int, stroke: Int = 0) = GradientDrawable().apply {
        setColor(color); cornerRadius = dp(r).toFloat()
        if (stroke != 0) setStroke(dp(1), stroke)
    }
}

/** How the controller was left. */
object ControllerPrefs {
    private fun p(c: Context) = c.getSharedPreferences("controller", Context.MODE_PRIVATE)
    private fun put(c: Context, k: String, v: Boolean) = p(c).edit().putBoolean(k, v).apply()
    fun ps(c: Context) = p(c).getBoolean("ps", false)
    fun setPs(c: Context, v: Boolean) = put(c, "ps", v)
    fun asXbox(c: Context) = p(c).getBoolean("asXbox", false)
    fun setAsXbox(c: Context, v: Boolean) = put(c, "asXbox", v)
    fun floating(c: Context) = p(c).getBoolean("floating", true)
    fun setFloating(c: Context, v: Boolean) = put(c, "floating", v)
    fun slide(c: Context) = p(c).getBoolean("slide", false)
    fun setSlide(c: Context, v: Boolean) = put(c, "slide", v)
    fun buzz(c: Context) = p(c).getBoolean("buzz", true)
    fun setBuzz(c: Context, v: Boolean) = put(c, "buzz", v)
    fun rumble(c: Context) = p(c).getBoolean("rumble", true)
    fun setRumble(c: Context, v: Boolean) = put(c, "rumble", v)
    fun size(c: Context) = p(c).getFloat("size", 1f).coerceIn(0.8f, 1.15f)
    fun setSize(c: Context, v: Float) = p(c).edit().putFloat("size", v).apply()
}
