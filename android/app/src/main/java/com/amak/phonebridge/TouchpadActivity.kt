package com.amak.phonebridge

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.Editable
import android.text.InputType
import android.text.TextUtils
import android.text.TextWatcher
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.SeekBar
import android.widget.Switch
import android.widget.TextView
import org.json.JSONObject
import java.text.DateFormat
import java.util.Date
import kotlin.math.roundToInt

/**
 * Mousepad: the phone as the laptop's touchpad, keyboard, media keys and slide clicker, one page
 * each. Works only while "Allow control from the phone" is on in the laptop's Nyx settings.
 */
class TouchpadActivity : Activity() {
    companion object {
        var current: TouchpadActivity? = null
        /** The laptop said phone control is switched off there. */
        fun refused() = current?.runOnUiThread { current?.say("Phone control is off on the laptop: Nyx > Settings > Allow control from the phone.") }
        private const val SENTINEL = "​" // one invisible character, so a backspace on "empty" still shows up
        private val TABS = listOf("Pad", "Keys", "Media", "Slides")
        private const val PAD = 0
        private const val KEYS = 1
        private const val SLIDES = 3
    }

    private val ui = Handler(Looper.getMainLooper())
    private lateinit var P: MainActivity.Palette
    private var tab = PAD
    private val pages = ArrayList<View>()
    private val tabs = ArrayList<TextView>()
    private lateinit var pad: PadView
    private lateinit var note: TextView
    private lateinit var status: TextView
    private lateinit var feel: View
    private lateinit var feelBtn: View
    private lateinit var keys: EditText
    private lateinit var typed: TextView
    private lateinit var mediaTitle: TextView
    private lateinit var mediaSub: TextView
    private lateinit var mediaArt: ImageView
    private lateinit var mediaPlay: ImageView
    private lateinit var clock: TextView
    private var slidesFrom = 0L
    private var wifiLock: WifiManager.WifiLock? = null

    private fun send(o: JSONObject) {
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) { say("Your laptop isn't linked. Open Nyx and turn Bridge on."); return }
        svc.sendPad(o)
    }
    private fun key(k: String) = send(JSONObject().put("t", "key").put("k", k))
    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()

    fun say(s: String) {
        if (!::note.isInitialized) return
        note.text = s; note.visibility = View.VISIBLE; ui.removeCallbacks(hideNote); ui.postDelayed(hideNote, 5000)
    }
    private val hideNote = Runnable { note.visibility = View.GONE }

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base)
        val mode = Looks.mode(Looks.get(base), base.resources.configuration.uiMode)
        if (mode != base.resources.configuration.uiMode)
            applyOverrideConfiguration(Configuration().also { it.uiMode = mode })
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        current = this
        val c = resources.configuration
        P = MainActivity.Palette((c.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES)
        val wide = c.orientation == Configuration.ORIENTATION_LANDSCAPE
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        window.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(P.canvas)) // behind the clock on newer Androids
        window.statusBarColor = P.canvas
        window.navigationBarColor = P.canvas
        @Suppress("DEPRECATION")
        window.decorView.systemUiVisibility = if (P.dark) 0 else
            View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR
        slidesFrom = savedInstanceState?.getLong("slidesFrom") ?: 0L

        val root = column()
        root.setBackgroundColor(P.canvas)
        root.fitsSystemWindows = true
        val inner = column()
        inner.setPadding(dp(14), dp(if (wide) 4 else 10), dp(14), dp(12))
        root.addView(inner, LinearLayout.LayoutParams(-1, -1))

        inner.addView(header())
        note = label("", 13f, P.ink)
        note.background = shape(P.tile2, 14)
        note.setPadding(dp(14), dp(10), dp(14), dp(10))
        note.visibility = View.GONE
        inner.addView(note, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) })
        feel = feelPanel()
        feel.visibility = View.GONE

        val stack = FrameLayout(this)
        pages.add(padPage(wide)); pages.add(keysPage()); pages.add(mediaPage(wide)); pages.add(slidesPage(wide))
        for (p in pages) stack.addView(p, FrameLayout.LayoutParams(-1, -1))
        stack.addView(feel, FrameLayout.LayoutParams(-1, -2, Gravity.TOP))
        inner.addView(stack, LinearLayout.LayoutParams(-1, 0, 1f).also { it.topMargin = dp(if (wide) 4 else 10) })
        val bar = tabBar()
        inner.addView(bar, LinearLayout.LayoutParams(-1, dp(50)).also { it.topMargin = dp(10) })
        setContentView(root)
        // sideways the keyboard leaves one line: that's for what you type
        if (wide) root.viewTreeObserver.addOnGlobalLayoutListener {
            val room = root.height - root.paddingTop - root.paddingBottom
            val see = if (room < dp(210)) View.GONE else View.VISIBLE
            if (bar.visibility != see) bar.visibility = see
        }
        show(MousepadPrefs.tab(this).coerceIn(0, pages.size - 1), fromTap = false)
    }

    override fun onSaveInstanceState(b: Bundle) {
        super.onSaveInstanceState(b)
        b.putLong("slidesFrom", slidesFrom)
    }

    override fun onResume() {
        super.onResume()
        // Wi-Fi dozes between packets to save power; the pointer would hitch after every pause
        try {
            @Suppress("DEPRECATION")
            val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
            wifiLock = applicationContext.getSystemService(WifiManager::class.java)
                .createWifiLock(mode, "nyx:mousepad").also { it.setReferenceCounted(false); it.acquire() }
        } catch (e: Exception) {}
        ticking.run()
    }

    override fun onPause() {
        super.onPause()
        ui.removeCallbacks(ticking)
        pad.letGo()
        for (r in repeats) ui.removeCallbacks(r)
        try { wifiLock?.release() } catch (e: Exception) {}
        wifiLock = null
    }

    override fun onDestroy() {
        if (current === this) current = null
        ui.removeCallbacksAndMessages(null)
        super.onDestroy()
    }

    /** The parts that change by themselves: the link, what plays, the clock. */
    private val ticking = object : Runnable {
        override fun run() {
            val kind = LinkService.linkKind
            status.text = if (kind.isEmpty()) "Not linked" else kind
            status.setTextColor(if (kind.isEmpty()) P.red else P.text2)
            if (tab == 2) renderMedia()
            if (tab == SLIDES) renderClock()
            ui.postDelayed(this, 500)
        }
    }

    // ------------------------------------------------------------------ frame

    private fun header(): View {
        val row = row()
        row.gravity = Gravity.CENTER_VERTICAL
        row.addView(label("Mousepad", 18f, P.ink, bold = true).also { it.setPadding(dp(4), 0, dp(10), 0) })
        status = label("", 12f, P.text2)
        row.addView(status, LinearLayout.LayoutParams(0, -2, 1f))
        row.addView(icon(R.drawable.ic_gamepad, "Controller") { startActivity(android.content.Intent(this, ControllerActivity::class.java)) }, LinearLayout.LayoutParams(dp(44), dp(44)))
        feelBtn = icon(R.drawable.ic_sliders, "Speed and scrolling") { feel.visibility = if (feel.visibility == View.VISIBLE) View.GONE else View.VISIBLE }
        row.addView(feelBtn, LinearLayout.LayoutParams(dp(44), dp(44)))
        val close = label("✕", 17f, P.ink)
        close.gravity = Gravity.CENTER
        close.contentDescription = "Close"
        close.isClickable = true
        close.setOnClickListener { finish() }
        row.addView(close, LinearLayout.LayoutParams(dp(44), dp(44)))
        return row
    }

    private fun tabBar(): View {
        val bar = row()
        bar.background = shape(P.tile, 25, P.line)
        bar.setPadding(dp(4), dp(4), dp(4), dp(4))
        TABS.forEachIndexed { i, s ->
            val b = label(s, 14f, P.text2, bold = true)
            b.gravity = Gravity.CENTER
            b.isClickable = true
            b.isFocusable = true
            b.setOnClickListener { it.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY); show(i, fromTap = true) }
            tabs.add(b)
            bar.addView(b, LinearLayout.LayoutParams(0, -1, 1f))
        }
        return bar
    }

    private fun show(i: Int, fromTap: Boolean) {
        if (tab == PAD && i != PAD) pad.letGo()
        tab = i
        MousepadPrefs.setTab(this, i)
        pages.forEachIndexed { n, p -> p.visibility = if (n == i) View.VISIBLE else View.GONE }
        tabs.forEachIndexed { n, b ->
            b.background = if (n == i) shape(P.ink, 21) else null
            b.setTextColor(if (n == i) P.onInk else P.text2)
            b.isSelected = n == i
        }
        feelBtn.visibility = if (i == PAD) View.VISIBLE else View.GONE
        feel.visibility = View.GONE
        if (i == KEYS) { if (fromTap && resources.configuration.orientation != Configuration.ORIENTATION_LANDSCAPE) showKeyboard() } else { hideKeyboard(); typed.text = ""; typedText.setLength(0); renderTyped() }
        if (i == 2) renderMedia()
        if (i == SLIDES) { if (slidesFrom == 0L) slidesFrom = SystemClock.elapsedRealtime(); renderClock() }
    }

    // ------------------------------------------------------------------ pad

    private fun padPage(wide: Boolean): View {
        pad = PadView(this, P, ::send)
        pad.motion.speed = MousepadPrefs.pointer(this)
        pad.scrollSpeed = MousepadPrefs.scroll(this)
        pad.natural = MousepadPrefs.natural(this)
        val left = click("Left", "left")
        val right = click("Right", "right")
        if (wide) {
            val r = row()
            r.addView(pad, LinearLayout.LayoutParams(0, -1, 1f))
            val side = column()
            side.addView(left, LinearLayout.LayoutParams(-1, 0, 1.6f))
            side.addView(right, LinearLayout.LayoutParams(-1, 0, 1f).also { it.topMargin = dp(8) })
            r.addView(side, LinearLayout.LayoutParams(dp(96), -1).also { it.marginStart = dp(8) })
            return r
        }
        val col = column()
        col.addView(pad, LinearLayout.LayoutParams(-1, 0, 1f))
        val b = row()
        b.addView(left, LinearLayout.LayoutParams(0, -1, 1.6f))
        b.addView(right, LinearLayout.LayoutParams(0, -1, 1f).also { it.marginStart = dp(8) })
        col.addView(b, LinearLayout.LayoutParams(-1, dp(64)).also { it.topMargin = dp(8) })
        return col
    }

    /** A real button: down while pressed, so it can drag with a finger of the other hand. */
    @SuppressLint("ClickableViewAccessibility")
    private fun click(s: String, b: String): View = btn(s) {}.apply {
        contentDescription = "$s click"
        // a screen reader's double tap is a whole click
        setOnClickListener { send(JSONObject().put("t", "click").put("b", b)) }
        setOnTouchListener { v, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    v.isPressed = true
                    v.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
                    send(JSONObject().put("t", "btn").put("b", b).put("down", true))
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    v.isPressed = false
                    send(JSONObject().put("t", "btn").put("b", b).put("down", false))
                }
            }
            true
        }
    }

    private fun feelPanel(): View {
        val col = column()
        col.background = shape(P.tile2, 22, P.line)
        col.setPadding(dp(18), dp(14), dp(18), dp(14))
        col.isClickable = true // touches don't reach the pad beneath
        fun slider(name: String, now: Float, set: (Float) -> Unit) {
            col.addView(label(name, 13f, P.text2))
            val s = SeekBar(this)
            s.max = 30
            s.progress = ((now - 0.5f) * 20).roundToInt().coerceIn(0, 30)
            s.progressTintList = ColorStateList.valueOf(P.ink)
            s.progressBackgroundTintList = ColorStateList.valueOf(P.text2)
            s.thumbTintList = ColorStateList.valueOf(P.ink)
            s.contentDescription = name
            s.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(b: SeekBar?, v: Int, user: Boolean) { if (user) set(0.5f + v / 20f) }
                override fun onStartTrackingTouch(b: SeekBar?) {}
                override fun onStopTrackingTouch(b: SeekBar?) {}
            })
            col.addView(s, LinearLayout.LayoutParams(-1, dp(40)))
        }
        slider("Pointer speed", MousepadPrefs.pointer(this)) { pad.motion.speed = it; MousepadPrefs.setPointer(this, it) }
        slider("Scroll speed", MousepadPrefs.scroll(this)) { pad.scrollSpeed = it; MousepadPrefs.setScroll(this, it) }
        val sw = Switch(this)
        sw.text = "Page follows your fingers"
        sw.textSize = 14f
        sw.setTextColor(P.ink)
        val states = arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf())
        sw.thumbTintList = ColorStateList(states, intArrayOf(P.onInk, P.ink))
        sw.trackTintList = ColorStateList(states, intArrayOf(P.ink, P.line))
        sw.isChecked = MousepadPrefs.natural(this)
        sw.setOnCheckedChangeListener { _, on -> pad.natural = on; MousepadPrefs.setNatural(this, on) }
        col.addView(sw, LinearLayout.LayoutParams(-1, dp(44)))
        col.addView(label("Tap, then drag: move things. Two fingers: scroll, pinch to zoom, tap for right click. Three fingers: up for all windows, sideways to switch, tap for middle click.", 12f, P.text2),
            LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(6) })
        return col
    }

    // ------------------------------------------------------------------ keys

    private val typedText = StringBuilder()
    private var hidden = false

    private fun keysPage(): View {
        val col = column()
        typed = label("", 16f, P.ink)
        typed.setPadding(dp(16), dp(14), dp(16), dp(14))
        typed.background = shape(P.tile, 18, P.line)
        typed.isSingleLine = true
        typed.ellipsize = TextUtils.TruncateAt.START
        typed.isClickable = true
        typed.setOnClickListener { hidden = !hidden; renderTyped() }
        col.addView(typed)

        // the keyboard field stays out of sight; what you type goes straight to the laptop
        keys = EditText(this)
        keys.alpha = 0f
        keys.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        keys.inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS or
            InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
        keys.imeOptions = EditorInfo.IME_ACTION_SEND or EditorInfo.IME_FLAG_NO_EXTRACT_UI or EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
        keys.isSaveEnabled = false
        keys.setText(SENTINEL)
        keys.setSelection(SENTINEL.length)
        keys.addTextChangedListener(typing)
        keys.setOnEditorActionListener { _, _, _ -> enter(); true }
        keys.setOnKeyListener { _, code, e ->
            if (e.action != KeyEvent.ACTION_DOWN) return@setOnKeyListener false
            when (code) {
                KeyEvent.KEYCODE_DEL -> { backspace(); true }
                KeyEvent.KEYCODE_ENTER -> { enter(); true }
                else -> false
            }
        }
        col.addView(keys, LinearLayout.LayoutParams(1, 1))

        fun line(vararg v: View) = col.addView(rowOf(*v), LinearLayout.LayoutParams(-1, dp(52)).also { it.topMargin = dp(8) })
        line(btn("Esc") { key("esc") }, btn("Tab") { key("tab") }, btn("Win") { key("win") }, btn("Enter") { enter() })
        line(hold("←", "Left") { key("left") }, hold("↑", "Up") { key("up") }, hold("↓", "Down") { key("down") }, hold("→", "Right") { key("right") })
        line(btn("Keyboard") { showKeyboard() }, hold("⌫", "Backspace") { backspace() })
        renderTyped()
        val scroll = ScrollView(this)
        scroll.isVerticalScrollBarEnabled = false
        scroll.addView(col)
        return scroll
    }

    private fun enter() { key("enter"); typedText.setLength(0); renderTyped() }
    private fun backspace() {
        key("backspace")
        if (typedText.isNotEmpty()) typedText.setLength(typedText.offsetByCodePoints(typedText.length, -1))
        renderTyped()
    }

    private fun renderTyped() {
        val empty = typedText.isEmpty()
        typed.setTextColor(if (empty) P.text2 else P.ink)
        typed.text = when {
            empty && hidden -> "Typing is hidden here. Tap to show"
            empty -> "What you type shows here. Tap to hide"
            hidden -> "•".repeat(typedText.length)
            else -> typedText.toString()
        }
    }

    private val typing = object : TextWatcher {
        private var busy = false
        override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
        override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
        override fun afterTextChanged(s: Editable?) {
            if (busy || s == null) return
            val t = s.toString()
            if (t == SENTINEL) return
            if (!t.contains(SENTINEL)) {
                backspace() // the invisible character was deleted
            } else {
                // the cursor can land before the invisible character: what's typed is everything else
                val parts = t.replace(SENTINEL, "").split('\n')
                parts.forEachIndexed { i, part ->
                    for (piece in part.chunked(500)) send(JSONObject().put("t", "type").put("text", piece))
                    typedText.append(part)
                    if (i < parts.size - 1) enter()
                }
                if (typedText.length > 200) typedText.delete(0, typedText.length - 200)
                renderTyped()
            }
            busy = true
            s.replace(0, s.length, SENTINEL)
            keys.setSelection(SENTINEL.length)
            busy = false
        }
    }

    private fun showKeyboard() {
        keys.requestFocus()
        getSystemService(InputMethodManager::class.java)?.showSoftInput(keys, InputMethodManager.SHOW_IMPLICIT)
    }

    private fun hideKeyboard() {
        getSystemService(InputMethodManager::class.java)?.hideSoftInputFromWindow(keys.windowToken, 0)
    }

    // ------------------------------------------------------------------ media

    private fun mediaPage(wide: Boolean): View {
        val card = column()
        card.background = shape(P.tile, 28, P.line)
        card.gravity = Gravity.CENTER
        card.setPadding(dp(20), dp(16), dp(20), dp(16))
        mediaArt = ImageView(this)
        mediaArt.background = shape(P.tile2, 24)
        mediaArt.clipToOutline = true
        mediaArt.imageTintList = null
        val art = dp(if (wide) 72 else 168)
        card.addView(mediaArt, LinearLayout.LayoutParams(art, art))
        mediaTitle = label("", 18f, P.ink, bold = true)
        mediaTitle.gravity = Gravity.CENTER
        mediaTitle.maxLines = 2
        mediaTitle.ellipsize = TextUtils.TruncateAt.END
        card.addView(mediaTitle, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(if (wide) 8 else 18) })
        mediaSub = label("", 13f, P.text2)
        mediaSub.gravity = Gravity.CENTER
        mediaSub.maxLines = 2
        card.addView(mediaSub, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(4) })

        mediaPlay = mediaBtn(R.drawable.ic_play, "Play or pause", true) { key("play_pause") }
        val play = rowOf(mediaBtn(R.drawable.ic_prev, "Previous", false) { key("prev_track") }, mediaPlay,
            mediaBtn(R.drawable.ic_next, "Next", false) { key("next_track") })
        val vol = rowOf(hold("Vol −", "Volume down") { key("vol_down") }, btn("Mute") { key("mute") }, hold("Vol +", "Volume up") { key("vol_up") })
        val controls = column()
        controls.addView(play, LinearLayout.LayoutParams(-1, if (wide) 0 else dp(72), if (wide) 1f else 0f))
        controls.addView(vol, LinearLayout.LayoutParams(-1, if (wide) 0 else dp(60), if (wide) 1f else 0f).also { it.topMargin = dp(8) })
        if (wide) {
            val r = row()
            r.addView(card, LinearLayout.LayoutParams(0, -1, 1f))
            r.addView(controls, LinearLayout.LayoutParams(0, -1, 1f).also { it.marginStart = dp(8) })
            return r
        }
        val col = column()
        col.addView(card, LinearLayout.LayoutParams(-1, 0, 1f))
        col.addView(controls, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) })
        return col
    }

    private var shownArt: Any? = this
    private fun renderMedia() {
        val s = LaptopMedia.state
        mediaTitle.text = s?.title ?: "Nothing playing"
        mediaSub.text = if (s == null) "The buttons still work for whatever plays on the laptop."
            else listOf(s.artist, s.app).filter { it.isNotEmpty() }.joinToString(" · ")
        if (shownArt !== s?.art) {
            shownArt = s?.art
            if (s?.art != null) { mediaArt.scaleType = ImageView.ScaleType.CENTER_CROP; mediaArt.imageTintList = null; mediaArt.setImageBitmap(s.art) }
            else { mediaArt.scaleType = ImageView.ScaleType.CENTER; mediaArt.imageTintList = ColorStateList.valueOf(P.text2); mediaArt.setImageResource(R.drawable.ic_music) }
        }
        mediaPlay.setImageResource(if (s?.playing == true) R.drawable.ic_pause else R.drawable.ic_play)
    }

    // ------------------------------------------------------------------ slides

    private fun slidesPage(wide: Boolean): View {
        val prev = btn("Previous") { key("left") }.also { it.textSize = 20f }
        val next = btn("Next", strong = true) { key("right") }.also { it.textSize = 26f }
        val col = column()
        val big = if (wide) row() else column()
        if (wide) {
            big.addView(prev, LinearLayout.LayoutParams(0, -1, 1f))
            big.addView(next, LinearLayout.LayoutParams(0, -1, 2f).also { it.marginStart = dp(8) })
        } else {
            big.addView(prev, LinearLayout.LayoutParams(-1, 0, 1f))
            big.addView(next, LinearLayout.LayoutParams(-1, 0, 2f).also { it.topMargin = dp(8) })
        }
        col.addView(big, LinearLayout.LayoutParams(-1, 0, 1f))
        col.addView(rowOf(btn("Start show") { key("f5"); slidesFrom = SystemClock.elapsedRealtime(); renderClock() },
            btn("Black") { key("b") }, btn("End show") { key("esc") }), LinearLayout.LayoutParams(-1, dp(54)).also { it.topMargin = dp(8) })
        clock = label("", 13f, P.text2)
        clock.gravity = Gravity.CENTER
        clock.setPadding(0, dp(10), 0, dp(2))
        clock.isClickable = true
        clock.setOnClickListener { slidesFrom = SystemClock.elapsedRealtime(); renderClock() }
        col.addView(clock)
        return col
    }

    private fun renderClock() {
        val s = (SystemClock.elapsedRealtime() - slidesFrom) / 1000
        clock.text = DateFormat.getTimeInstance(DateFormat.SHORT).format(Date()) + "  ·  " + "%d:%02d".format(java.util.Locale.ROOT, s / 60, s % 60) + " since start  ·  volume keys flip slides"
    }

    override fun onKeyDown(code: Int, e: KeyEvent): Boolean {
        if (tab == SLIDES && (code == KeyEvent.KEYCODE_VOLUME_DOWN || code == KeyEvent.KEYCODE_VOLUME_UP)) {
            if (e.repeatCount == 0) key(if (code == KeyEvent.KEYCODE_VOLUME_DOWN) "right" else "left")
            return true
        }
        return super.onKeyDown(code, e)
    }

    // ------------------------------------------------------------------ building blocks

    private fun column() = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
    private fun row() = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }

    private fun label(s: String, size: Float, color: Int, bold: Boolean = false): TextView = TextView(this).apply {
        text = s; textSize = size; setTextColor(color)
        typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
    }

    private fun shape(color: Int, r: Int, stroke: Int = 0) = GradientDrawable().apply {
        setColor(color); cornerRadius = dp(r).toFloat()
        if (stroke != 0) setStroke(dp(1), stroke)
    }

    private fun pressed(fill: Int, stroke: Int) = RippleDrawable(ColorStateList.valueOf((P.text2 and 0xFFFFFF) or 0x40000000), shape(fill, 20, stroke), null)

    private fun btn(s: String, strong: Boolean = false, onClick: () -> Unit): TextView = label(s, 15f, if (strong) P.onInk else P.ink, bold = true).apply {
        gravity = Gravity.CENTER
        background = pressed(if (strong) P.ink else P.tile, if (strong) 0 else P.line)
        isClickable = true
        isFocusable = true
        setOnClickListener { it.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY); onClick() }
    }

    private val repeats = ArrayList<Runnable>()

    /** A button that repeats while held, like a key. */
    @SuppressLint("ClickableViewAccessibility")
    private fun hold(s: String, name: String, onKey: () -> Unit): View {
        val b = btn(s, onClick = onKey)
        b.contentDescription = name
        val again = object : Runnable { override fun run() { onKey(); ui.postDelayed(this, 70) } }
        repeats.add(again)
        b.setOnTouchListener { v, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    v.isPressed = true
                    v.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
                    onKey()
                    ui.postDelayed(again, 400)
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> { v.isPressed = false; ui.removeCallbacks(again) }
            }
            true
        }
        return b
    }

    private fun icon(res: Int, name: String, onClick: () -> Unit) = ImageView(this).apply {
        setImageResource(res)
        imageTintList = ColorStateList.valueOf(P.ink)
        setPadding(dp(11), dp(11), dp(11), dp(11))
        contentDescription = name
        isClickable = true
        isFocusable = true
        setOnClickListener { onClick() }
    }

    private fun mediaBtn(res: Int, name: String, strong: Boolean, onClick: () -> Unit) = ImageView(this).apply {
        setImageResource(res)
        scaleType = ImageView.ScaleType.CENTER
        imageTintList = ColorStateList.valueOf(if (strong) P.onInk else P.ink)
        background = pressed(if (strong) P.ink else P.tile, if (strong) 0 else P.line)
        contentDescription = name
        isClickable = true
        isFocusable = true
        setOnClickListener { it.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY); onClick() }
    }

    private fun rowOf(vararg views: View): LinearLayout {
        val r = row()
        views.forEachIndexed { i, v -> r.addView(v, LinearLayout.LayoutParams(0, -1, 1f).also { if (i > 0) it.marginStart = dp(8) }) }
        return r
    }
}

/** How the mousepad was left: its page, and how it feels. */
object MousepadPrefs {
    private fun p(c: Context) = c.getSharedPreferences("remote", Context.MODE_PRIVATE)
    fun tab(c: Context) = p(c).getInt("tab", if (p(c).getBoolean("slides", false)) 3 else 0) // "slides": before there were four
    fun setTab(c: Context, v: Int) = p(c).edit().putInt("tab", v).apply()
    fun pointer(c: Context) = p(c).getFloat("pointer", 1f).coerceIn(0.5f, 2f)
    fun setPointer(c: Context, v: Float) = p(c).edit().putFloat("pointer", v).apply()
    fun scroll(c: Context) = p(c).getFloat("scroll", 1f).coerceIn(0.5f, 2f)
    fun setScroll(c: Context, v: Float) = p(c).edit().putFloat("scroll", v).apply()
    fun natural(c: Context) = p(c).getBoolean("natural", true)
    fun setNatural(c: Context, v: Boolean) = p(c).edit().putBoolean("natural", v).apply()
}
