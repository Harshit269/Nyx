package com.amak.phonebridge

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.RectF
import android.os.Build
import android.os.SystemClock
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import org.json.JSONObject
import kotlin.math.hypot
import kotlin.math.roundToInt

/**
 * The mousepad's touch surface: dots that light up under the fingers. What the fingers mean is
 * [PadGesture]'s; this hands it the touches and sends what comes out.
 */
@SuppressLint("ViewConstructor")
internal class PadView(c: Context, private val pal: MainActivity.Palette, private val send: (JSONObject) -> Unit) : View(c), PadGesture.Out {
    private val density = resources.displayMetrics.density
    private val gesture = PadGesture(this)
    val motion = PadMotion()
    var scrollSpeed = 1f
    /** The page follows the fingers, like on the phone. */
    var natural = true
    /** Told the first time the pad is used, so the hint can go. */
    var hint = true

    private var dragging = false
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val edge = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = density; color = pal.line }
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = pal.text2; textAlign = Paint.Align.CENTER
        textSize = 13f * resources.displayMetrics.density * resources.configuration.fontScale
    }
    private val box = RectF()

    init { contentDescription = "Mousepad. One finger moves the pointer, tap to click, two fingers scroll." }

    // ------------------------------------------------------------------ touches

    private fun fingers(e: MotionEvent, without: Int = -1) =
        (0 until e.pointerCount).filter { it != without }.map { PadGesture.P(e.getPointerId(it), e.getX(it) / density, e.getY(it) / density) }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                if (e.actionMasked == MotionEvent.ACTION_DOWN) parent?.requestDisallowInterceptTouchEvent(true)
                gesture.down(fingers(e), e.eventTime)
            }
            MotionEvent.ACTION_MOVE -> gesture.move(fingers(e), e.eventTime)
            MotionEvent.ACTION_POINTER_UP, MotionEvent.ACTION_UP -> gesture.up(fingers(e, e.actionIndex), e.eventTime)
            MotionEvent.ACTION_CANCEL -> gesture.cancel()
        }
        glow(e)
        return true
    }

    /** Nothing stays held down when the pad goes away. */
    fun letGo() = gesture.cancel()

    override fun onDetachedFromWindow() { letGo(); super.onDetachedFromWindow() }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        super.onLayout(changed, l, t, r, b)
        // keeps Android's back swipe off the pad's sides (Android allows 200 dp of it)
        if (Build.VERSION.SDK_INT >= 29) {
            val h = (200 * density).toInt().coerceAtMost(height)
            val top = (height - h) / 2
            val w = (40 * density).toInt()
            systemGestureExclusionRects = listOf(Rect(0, top, w, top + h), Rect(width - w, top, width, top + h))
        }
    }

    // ------------------------------------------------------------------ what comes out

    private val due = Runnable { gesture.timer() }
    override fun timer(ms: Long?) { removeCallbacks(due); if (ms != null) postDelayed(due, ms) }

    override fun moveStart() = motion.start()

    override fun move(dx: Float, dy: Float, ms: Long) {
        val (x, y) = motion.move(dx, dy, ms)
        if (x != 0 || y != 0) send(JSONObject().put("t", "mouse").put("dx", x).put("dy", y))
    }

    override fun button(b: String, down: Boolean) {
        if (down && !dragging) performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
        send(JSONObject().put("t", "btn").put("b", b).put("down", down))
    }

    override fun click(b: String) {
        performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
        send(JSONObject().put("t", "click").put("b", b))
    }

    private var restX = 0f
    private var restY = 0f
    override fun scroll(dx: Float, dy: Float) {
        val way = if (natural) scrollSpeed else -scrollSpeed
        restX += dx * way; restY += dy * way
        val x = restX.roundToInt()
        val y = restY.roundToInt()
        if (x == 0 && y == 0) return
        restX -= x; restY -= y
        send(JSONObject().put("t", "scroll").put("dx", x).put("dy", y))
    }

    private var gliding: Glide? = null
    private var glideAt = 0L
    private val glideStep = object : Runnable {
        override fun run() {
            val g = gliding ?: return
            val now = SystemClock.uptimeMillis()
            val (x, y) = g.step(now - glideAt)
            glideAt = now
            scroll(x, y)
            if (g.over) gliding = null else postOnAnimation(this)
        }
    }
    override fun glide(vx: Float, vy: Float) {
        gliding = Glide(vx, vy).takeIf { !it.over } ?: return
        glideAt = SystemClock.uptimeMillis()
        postOnAnimation(glideStep)
    }
    override fun stopGlide() { gliding = null; removeCallbacks(glideStep); restX = 0f; restY = 0f }

    private var zoomRest = 0f
    override fun zoom(d: Float) {
        zoomRest += d * 3f // a notch of zoom (120) for each 40 dp
        val n = zoomRest.roundToInt()
        if (n == 0) return
        zoomRest -= n
        send(JSONObject().put("t", "zoom").put("d", n))
    }

    override fun action(g: String) {
        performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        send(JSONObject().put("t", "gesture").put("g", g))
    }

    override fun dragging(on: Boolean) {
        dragging = on
        if (on) performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        invalidate()
    }

    // ------------------------------------------------------------------ looks

    private val spots = FloatArray(20) // x, y of up to ten fingers
    private var count = 0
    private var bright = 0f
    private var faded = 0L

    private fun glow(e: MotionEvent) {
        val ended = e.actionMasked == MotionEvent.ACTION_UP || e.actionMasked == MotionEvent.ACTION_CANCEL
        if (ended) { faded = SystemClock.uptimeMillis(); hint = false }
        else {
            count = minOf(e.pointerCount, 10)
            for (i in 0 until count) { spots[i * 2] = e.getX(i); spots[i * 2 + 1] = e.getY(i) }
            bright = 1f
            faded = 0L
        }
        postInvalidateOnAnimation()
    }

    override fun onDraw(canvas: Canvas) {
        val r = 28 * density
        box.set(density / 2, density / 2, width - density / 2, height - density / 2)
        fill.color = pal.tile
        canvas.drawRoundRect(box, r, r, fill)
        canvas.drawRoundRect(box, r, r, edge)
        if (faded > 0) {
            bright = 1f - (SystemClock.uptimeMillis() - faded) / 280f
            if (bright <= 0f) { bright = 0f; faded = 0L; count = 0 } else postInvalidateOnAnimation()
        }
        val step = 18 * density
        val reach = 62 * density
        val x0 = (width % step) / 2 + step / 2
        var y = (height % step) / 2 + step / 2
        val low = if (pal.dark) 0xFF2A2A2A.toInt() else 0xFFD8D8D8.toInt()
        while (y < height) {
            var x = x0
            while (x < width) {
                var q = 0f
                for (i in 0 until count) q = maxOf(q, 1f - hypot(x - spots[i * 2], y - spots[i * 2 + 1]) / reach)
                q *= bright
                fill.color = if (q <= 0f) low else if (dragging) mix(low, pal.red, q) else mix(low, pal.ink, q)
                canvas.drawCircle(x, y, (1.3f + 2.6f * q) * density, fill)
                x += step
            }
            y += step
        }
        val say = when {
            dragging -> "Dragging: lift your finger to drop"
            hint -> "Tap to click · two fingers to scroll · hold to drag"
            else -> return
        }
        text.textSize = text.textSize.coerceAtMost(width / 24f)
        val w = text.measureText(say) / 2 + 14 * density
        val cy = height - 30 * density
        fill.color = pal.tile
        canvas.drawRoundRect(width / 2f - w, cy - 18 * density, width / 2f + w, cy + 12 * density, 15 * density, 15 * density, fill)
        canvas.drawText(say, width / 2f, cy, text)
    }

    private fun mix(a: Int, b: Int, k: Float): Int {
        fun ch(s: Int): Int { val u = (a shr s) and 255; val v = (b shr s) and 255; return (u + (v - u) * k).toInt() shl s }
        return (255 shl 24) or ch(16) or ch(8) or ch(0)
    }
}
