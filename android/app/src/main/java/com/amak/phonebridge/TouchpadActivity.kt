package com.amak.phonebridge

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.Editable
import android.text.InputType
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
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONObject
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * The phone as the laptop's touchpad, keyboard and slide clicker.
 *
 * Touchpad: one finger moves the pointer, a tap clicks, two fingers scroll, a two-finger tap
 * right-clicks, and press-and-hold starts a drag. Slides: big Previous / Next buttons, and
 * the phone's volume buttons flip slides too. Works only while "Allow phone control" is on
 * in the laptop's Nyx settings.
 */
class TouchpadActivity : Activity() {
    companion object {
        var current: TouchpadActivity? = null
        /** The laptop said phone control is switched off there. */
        fun refused() = current?.runOnUiThread { current?.say("Phone control is off on the laptop: Nyx > Settings > Allow phone control.") }
    }

    private val ui = Handler(Looper.getMainLooper())
    private val black = Color.BLACK
    private val tile = 0xFF141414.toInt()
    private val tile2 = 0xFF222222.toInt()
    private val ink = Color.WHITE
    private val dim = 0xFF8A8A8A.toInt()
    private val red = 0xFFD71921.toInt()

    private lateinit var note: TextView
    private lateinit var padPage: View
    private lateinit var slidesPage: View
    private lateinit var keys: EditText
    private var slides = false
    private lateinit var modeA: TextView
    private lateinit var modeB: TextView

    private fun send(o: JSONObject) {
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) { say("Your laptop isn't linked. Open Nyx and turn Bridge on."); return }
        svc.send(o)
    }
    private fun key(k: String) = send(JSONObject().put("t", "key").put("k", k))
    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()

    fun say(s: String) { note.text = s; note.visibility = View.VISIBLE; ui.removeCallbacks(hideNote); ui.postDelayed(hideNote, 5000) }
    private val hideNote = Runnable { note.visibility = View.GONE }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        current = this
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        window.statusBarColor = black
        window.navigationBarColor = black

        val root = LinearLayout(this)
        root.orientation = LinearLayout.VERTICAL
        root.setBackgroundColor(black)
        root.setPadding(dp(16), dp(14), dp(16), dp(16))

        // top: title, Touchpad | Slides, close
        val top = LinearLayout(this)
        top.orientation = LinearLayout.HORIZONTAL
        top.gravity = Gravity.CENTER_VERTICAL
        top.addView(label("REMOTE", 12f, dim, bold = true).also { it.letterSpacing = 0.14f },
            LinearLayout.LayoutParams(0, -2, 1f))
        val seg = LinearLayout(this)
        seg.orientation = LinearLayout.HORIZONTAL
        seg.background = round(tile, 22)
        seg.setPadding(dp(3), dp(3), dp(3), dp(3))
        modeA = segBtn("Touchpad") { mode(false) }
        modeB = segBtn("Slides") { mode(true) }
        seg.addView(modeA); seg.addView(modeB)
        top.addView(seg)
        val close = label("✕", 18f, ink, bold = false)
        close.gravity = Gravity.CENTER
        close.setOnClickListener { finish() }
        close.contentDescription = "Close"
        top.addView(close, LinearLayout.LayoutParams(dp(44), dp(44)).also { it.marginStart = dp(6) })
        root.addView(top)

        note = label("", 13f, ink, bold = false)
        note.background = round(0xFF2A0A0B.toInt(), 14)
        note.setPadding(dp(14), dp(10), dp(14), dp(10))
        note.visibility = View.GONE
        root.addView(note, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })

        val pages = FrameLayout(this)
        padPage = buildPad()
        slidesPage = buildSlides()
        pages.addView(padPage, FrameLayout.LayoutParams(-1, -1))
        pages.addView(slidesPage, FrameLayout.LayoutParams(-1, -1))
        root.addView(pages, LinearLayout.LayoutParams(-1, 0, 1f).also { it.topMargin = dp(12) })

        // the keyboard field stays out of sight; what you type goes straight to the laptop
        keys = EditText(this)
        keys.alpha = 0f
        keys.inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS or
            InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
        keys.imeOptions = EditorInfo.IME_ACTION_SEND or EditorInfo.IME_FLAG_NO_EXTRACT_UI
        keys.setText(SENTINEL)
        keys.setSelection(SENTINEL.length)
        keys.addTextChangedListener(typing)
        keys.setOnEditorActionListener { _, _, _ -> key("enter"); true }
        keys.setOnKeyListener { _, code, e ->
            if (e.action != KeyEvent.ACTION_DOWN) return@setOnKeyListener false
            when (code) {
                KeyEvent.KEYCODE_DEL -> { key("backspace"); true }
                KeyEvent.KEYCODE_ENTER -> { key("enter"); true }
                else -> false
            }
        }
        root.addView(keys, LinearLayout.LayoutParams(1, 1))

        setContentView(root)
        mode(TouchpadPrefs.slides(this))
    }

    override fun onDestroy() {
        if (current === this) current = null
        if (dragging) send(JSONObject().put("t", "btn").put("b", "left").put("down", false))
        super.onDestroy()
    }

    private fun mode(s: Boolean) {
        slides = s
        TouchpadPrefs.setSlides(this, s)
        padPage.visibility = if (s) View.GONE else View.VISIBLE
        slidesPage.visibility = if (s) View.VISIBLE else View.GONE
        for ((b, on) in listOf(modeA to !s, modeB to s)) {
            b.background = round(if (on) ink else tile, 19)
            b.setTextColor(if (on) black else ink)
        }
        if (s) hideKeyboard()
    }

    // ------------------------------------------------------------------ touchpad

    private fun buildPad(): View {
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        val pad = Pad(this)
        col.addView(pad, LinearLayout.LayoutParams(-1, 0, 1f))

        col.addView(row(
            btn("Left click") { send(JSONObject().put("t", "click").put("b", "left")) },
            btn("Right click") { send(JSONObject().put("t", "click").put("b", "right")) }
        ), LinearLayout.LayoutParams(-1, dp(60)).also { it.topMargin = dp(10) })
        col.addView(row(
            btn("Keyboard") { showKeyboard() },
            btn("Esc") { key("esc") },
            btn("Tab") { key("tab") },
            btn("Win") { key("win") }
        ), LinearLayout.LayoutParams(-1, dp(52)).also { it.topMargin = dp(8) })
        col.addView(row(
            btn("Vol −") { key("vol_down") },
            btn("Mute") { key("mute") },
            btn("Vol +") { key("vol_up") },
            btn("⏯") { key("play_pause") }
        ), LinearLayout.LayoutParams(-1, dp(52)).also { it.topMargin = dp(8) })
        return col
    }

    private var dragging = false

    /** The touch surface. */
    @SuppressLint("ViewConstructor")
    private inner class Pad(c: Context) : View(c) {
        private val p = Paint(Paint.ANTI_ALIAS_FLAG)
        private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = dim; textSize = 13f * resources.displayMetrics.scaledDensity; textAlign = Paint.Align.CENTER
            typeface = Typeface.create("sans-serif", Typeface.NORMAL)
        }
        private val box = RectF()
        private val density = resources.displayMetrics.density

        private var downAt = 0L
        private var downX = 0f
        private var downY = 0f
        private var lastX = 0f
        private var lastY = 0f
        private var moved = false
        private var fingers = 1
        private var accX = 0f
        private var accY = 0f
        private var scrollAcc = 0f
        private var scrollAccX = 0f
        private val slop = 8f * density

        private val hold = Runnable {
            if (!moved && fingers == 1) {
                dragging = true
                performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                send(JSONObject().put("t", "btn").put("b", "left").put("down", true))
            }
        }
        private val flush = Runnable { flushMove() }

        init { contentDescription = "Touchpad" }

        override fun onDraw(canvas: Canvas) {
            box.set(0f, 0f, width.toFloat(), height.toFloat())
            p.color = tile
            canvas.drawRoundRect(box, 26 * density, 26 * density, p)
            // a quiet dot grid, like the laptop app's dot matrix
            p.color = 0xFF2C2C2C.toInt()
            val step = 22 * density
            var y = step
            while (y < height) {
                var x = step
                while (x < width) { canvas.drawCircle(x, y, 1.4f * density, p); x += step }
                y += step
            }
            val cx = width / 2f
            val cy = height - 28 * density
            canvas.drawText(if (dragging) "Dragging: lift your finger to drop" else "Tap to click · two fingers to scroll · hold to drag", cx, cy, text)
        }

        @SuppressLint("ClickableViewAccessibility")
        override fun onTouchEvent(e: MotionEvent): Boolean {
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    downAt = e.eventTime; downX = e.x; downY = e.y; lastX = e.x; lastY = e.y
                    moved = false; fingers = 1
                    postDelayed(hold, 450)
                }
                MotionEvent.ACTION_POINTER_DOWN -> {
                    fingers = maxOf(fingers, e.pointerCount)
                    removeCallbacks(hold)
                    lastX = avgX(e); lastY = avgY(e)
                }
                MotionEvent.ACTION_POINTER_UP -> {
                    // the remaining finger carries on from where it is, without a jump
                    val keep = if (e.actionIndex == 0) 1 else 0
                    lastX = e.getX(keep); lastY = e.getY(keep)
                }
                MotionEvent.ACTION_MOVE -> {
                    if (!moved && hypot(e.x - downX, e.y - downY) > slop) { moved = true; removeCallbacks(hold) }
                    if (e.pointerCount >= 2) {
                        val x = avgX(e); val y = avgY(e)
                        scrollAcc += (y - lastY) / density
                        scrollAccX += (x - lastX) / density
                        lastX = x; lastY = y
                        if (abs(scrollAcc) >= 4f || abs(scrollAccX) >= 4f) {
                            send(JSONObject().put("t", "scroll").put("dy", scrollAcc.roundToInt()).put("dx", scrollAccX.roundToInt()))
                            scrollAcc = 0f; scrollAccX = 0f
                        }
                    } else if (fingers == 1 || dragging) {
                        val dx = (e.x - lastX) / density
                        val dy = (e.y - lastY) / density
                        lastX = e.x; lastY = e.y
                        // faster swipes travel further, slow ones stay precise
                        val speed = hypot(dx, dy)
                        val gain = 1.6f + min(speed / 6f, 2.6f)
                        accX += dx * gain; accY += dy * gain
                        removeCallbacks(flush)
                        postDelayed(flush, 12)
                    }
                }
                MotionEvent.ACTION_UP -> {
                    removeCallbacks(hold)
                    flushMove()
                    if (dragging) {
                        dragging = false
                        send(JSONObject().put("t", "btn").put("b", "left").put("down", false))
                        invalidate()
                    } else if (!moved && e.eventTime - downAt < 280) {
                        send(JSONObject().put("t", "click").put("b", if (fingers >= 2) "right" else "left"))
                        performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
                    }
                }
                MotionEvent.ACTION_CANCEL -> { removeCallbacks(hold); if (dragging) { dragging = false; send(JSONObject().put("t", "btn").put("b", "left").put("down", false)) } }
            }
            if (dragging) invalidate()
            return true
        }

        private fun flushMove() {
            val x = accX.roundToInt(); val y = accY.roundToInt()
            if (x == 0 && y == 0) return
            accX -= x; accY -= y
            send(JSONObject().put("t", "mouse").put("dx", x).put("dy", y))
        }

        private fun avgX(e: MotionEvent): Float { var s = 0f; for (i in 0 until e.pointerCount) s += e.getX(i); return s / e.pointerCount }
        private fun avgY(e: MotionEvent): Float { var s = 0f; for (i in 0 until e.pointerCount) s += e.getY(i); return s / e.pointerCount }
    }

    // ------------------------------------------------------------------ keyboard

    private val SENTINEL = "​" // one invisible character, so a backspace on "empty" still shows up

    private val typing = object : TextWatcher {
        private var busy = false
        override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
        override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
        override fun afterTextChanged(s: Editable?) {
            if (busy || s == null) return
            val t = s.toString()
            if (t == SENTINEL) return
            if (!t.startsWith(SENTINEL)) {
                key("backspace") // the invisible character was deleted
            } else {
                val added = t.substring(SENTINEL.length)
                val parts = added.split('\n')
                parts.forEachIndexed { i, part ->
                    if (part.isNotEmpty()) send(JSONObject().put("t", "type").put("text", part.take(500)))
                    if (i < parts.size - 1) key("enter")
                }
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

    // ------------------------------------------------------------------ slides

    private fun buildSlides(): View {
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        val prev = big("Previous", tile2, ink) { key("left") }
        val next = big("Next", ink, black) { key("right") }
        col.addView(prev, LinearLayout.LayoutParams(-1, 0, 1f))
        col.addView(next, LinearLayout.LayoutParams(-1, 0, 2f).also { it.topMargin = dp(10) })
        col.addView(row(
            btn("Start show") { key("f5") },
            btn("Black screen") { key("b") },
            btn("End show") { key("esc") }
        ), LinearLayout.LayoutParams(-1, dp(56)).also { it.topMargin = dp(10) })
        val hint = label("The volume buttons flip slides too: down for next, up for previous.", 13f, dim, bold = false)
        hint.gravity = Gravity.CENTER
        col.addView(hint, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        return col
    }

    override fun onKeyDown(code: Int, e: KeyEvent): Boolean {
        if (slides && code == KeyEvent.KEYCODE_VOLUME_DOWN) { key("right"); return true }
        if (slides && code == KeyEvent.KEYCODE_VOLUME_UP) { key("left"); return true }
        return super.onKeyDown(code, e)
    }

    // ------------------------------------------------------------------ building blocks

    private fun label(s: String, size: Float, color: Int, bold: Boolean): TextView = TextView(this).apply {
        text = s; textSize = size; setTextColor(color)
        typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
    }

    private fun round(color: Int, r: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(r).toFloat() }

    private fun segBtn(s: String, onClick: () -> Unit): TextView = label(s, 13f, ink, bold = true).apply {
        gravity = Gravity.CENTER
        setPadding(dp(14), dp(8), dp(14), dp(8))
        setOnClickListener { onClick() }
    }

    private fun btn(s: String, onClick: () -> Unit): TextView = label(s, 14f, ink, bold = true).apply {
        gravity = Gravity.CENTER
        background = round(tile2, 18)
        isClickable = true
        setOnClickListener { it.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY); onClick() }
    }

    private fun big(s: String, bg: Int, fg: Int, onClick: () -> Unit): TextView = label(s, 26f, fg, bold = true).apply {
        gravity = Gravity.CENTER
        background = round(bg, 28)
        isClickable = true
        setOnClickListener { it.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY); onClick() }
    }

    private fun row(vararg views: View): LinearLayout {
        val r = LinearLayout(this)
        r.orientation = LinearLayout.HORIZONTAL
        views.forEachIndexed { i, v -> r.addView(v, LinearLayout.LayoutParams(0, -1, 1f).also { if (i > 0) it.marginStart = dp(8) }) }
        return r
    }
}

/** Remembers whether the remote was last on Touchpad or Slides. */
object TouchpadPrefs {
    private fun p(c: Context) = c.getSharedPreferences("remote", Context.MODE_PRIVATE)
    fun slides(c: Context) = p(c).getBoolean("slides", false)
    fun setSlides(c: Context, v: Boolean) = p(c).edit().putBoolean("slides", v).apply()
}
