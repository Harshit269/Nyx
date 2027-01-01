package com.amak.phonebridge

import android.animation.ValueAnimator
import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.os.Bundle
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.view.accessibility.AccessibilityNodeInfo
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.roundToInt

/** Whether Android's animations are on. */
fun motionOn() = ValueAnimator.areAnimatorsEnabled()

/** A cover as a soft blur: shrunk to nothing, then grown back a step at a time. */
fun softBlur(b: android.graphics.Bitmap): android.graphics.Bitmap {
    var x = android.graphics.Bitmap.createScaledBitmap(b, 64, 64, true)
    x = android.graphics.Bitmap.createScaledBitmap(x, 16, 16, true)
    x = android.graphics.Bitmap.createScaledBitmap(x, 5, 5, true)
    for (n in intArrayOf(9, 16, 28, 50, 90, 160)) x = android.graphics.Bitmap.createScaledBitmap(x, n, n, true)
    return x
}

/**
 * A thick slider of dots (volume, brightness): three rows, lit up to the value. Drag anywhere
 * along it. It only takes the finger once it moves sideways, so the page still scrolls.
 */
class DotSlider(c: Context) : View(c) {
    var ink = 0xFFFFFFFF.toInt()
    var off = 0xFF1E1E1E.toInt()
    var red = 0xFFEB2F37.toInt()
    /** 0..100; -1 is unknown (nothing lit, can't be moved). */
    var value = -1
        set(v) { if (field != v && !dragging) { field = v; invalidate() } }
    var dim = false
        set(v) { field = v; invalidate() }
    var onSet: ((Int) -> Unit)? = null
    /** While the finger moves, and -1 when it lifts. */
    var onDrag: ((Int) -> Unit)? = null
    /** Set by hand, once the finger lifts: also where it was already. */
    var onDone: (() -> Unit)? = null

    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private var dragging = false
    private var downX = 0f
    private var lastBuzz = -1

    private fun cols() = ((width - 2 * d) / (9f * d)).toInt().coerceAtLeast(1)

    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), (48 * d).toInt())

    override fun onDraw(c: Canvas) {
        val n = cols()
        val step = width.toFloat() / n
        val r = 2.7f * d
        val lit = if (value < 0) 0 else ceil(n * value / 100f).toInt()
        for (i in 0 until n) {
            p.color = if (i < lit) (if (i == lit - 1) red else ink) else off
            if (dim && i < lit) p.alpha = 90
            for (row in -1..1) c.drawCircle(step * (i + .5f), height / 2f + row * 9f * d, r, p)
        }
    }

    private fun at(x: Float) = (x / width * 100).roundToInt().coerceIn(0, 100)

    private fun move(v: Int) {
        if (v == value) return
        dragging = false
        value = v
        dragging = true
        if (abs(v - lastBuzz) >= 5) { lastBuzz = v; performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK) }
        onDrag?.invoke(v)
        onSet?.invoke(v)
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (value < 0 || !isEnabled) return false
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> downX = e.x
            MotionEvent.ACTION_MOVE -> {
                if (!dragging && abs(e.x - downX) > 8 * d) { dragging = true; parent.requestDisallowInterceptTouchEvent(true) }
                if (dragging) move(at(e.x))
            }
            MotionEvent.ACTION_UP -> {
                if (!dragging) { dragging = true; move(at(e.x)) }
                dragging = false
                onDrag?.invoke(-1)
                onDone?.invoke()
            }
            MotionEvent.ACTION_CANCEL -> { dragging = false; onDrag?.invoke(-1) }
        }
        return true
    }

    override fun onInitializeAccessibilityNodeInfo(i: AccessibilityNodeInfo) {
        super.onInitializeAccessibilityNodeInfo(i)
        i.className = "android.widget.SeekBar"
        if (value < 0) return
        i.rangeInfo = AccessibilityNodeInfo.RangeInfo.obtain(AccessibilityNodeInfo.RangeInfo.RANGE_TYPE_INT, 0f, 100f, value.toFloat())
        i.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_FORWARD)
        i.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_BACKWARD)
    }

    override fun performAccessibilityAction(action: Int, args: Bundle?): Boolean {
        if (value >= 0 && (action == AccessibilityNodeInfo.ACTION_SCROLL_FORWARD || action == AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD)) {
            move((value + if (action == AccessibilityNodeInfo.ACTION_SCROLL_FORWARD) 5 else -5).coerceIn(0, 100))
            dragging = false
            onDrag?.invoke(-1)
            if (action == AccessibilityNodeInfo.ACTION_SCROLL_FORWARD) onDone?.invoke()
            return true
        }
        return super.performAccessibilityAction(action, args)
    }
}

/** The song as one row of dots, with the moment in red. Drag it (or tap) to go somewhere else. */
class DotSeek(c: Context) : View(c) {
    var ink = 0xFFFFFFFF.toInt()
    var off = 0x40FFFFFF
    var red = 0xFFEB2F37.toInt()
    var length = 0L
        set(v) { field = v; invalidate() }
    var pos = 0L
        set(v) { if (!dragging) { field = v; invalidate() } }
    var canSeek = false
    var onSeek: ((Long) -> Unit)? = null
    /** Where the finger is, so the time can follow. */
    var onDrag: ((Long) -> Unit)? = null

    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private var dragging = false

    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), (32 * d).toInt())

    override fun onDraw(c: Canvas) {
        val n = (width / (8 * d)).toInt().coerceAtLeast(1)
        val step = width.toFloat() / n
        val now = if (length > 0) (n * pos / length).toInt().coerceIn(0, n - 1) else -1
        for (i in 0 until n) {
            p.color = if (i == now) red else if (i < now) ink else off
            c.drawCircle(step * (i + .5f), height / 2f, (if (i == now) 4f else 2f) * d, p)
        }
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (!canSeek || length <= 0) return false
        val at = (e.x / width).coerceIn(0f, 1f).let { (it * length).toLong() }
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_MOVE -> {
                parent.requestDisallowInterceptTouchEvent(true)
                dragging = false; pos = at; dragging = true
                onDrag?.invoke(at)
            }
            MotionEvent.ACTION_UP -> { dragging = false; pos = at; onSeek?.invoke(at) }
            MotionEvent.ACTION_CANCEL -> { dragging = false; onDrag?.invoke(-1) }
        }
        return true
    }

    override fun onInitializeAccessibilityNodeInfo(i: AccessibilityNodeInfo) {
        super.onInitializeAccessibilityNodeInfo(i)
        i.className = "android.widget.SeekBar"
        if (length > 0) i.rangeInfo = AccessibilityNodeInfo.RangeInfo.obtain(AccessibilityNodeInfo.RangeInfo.RANGE_TYPE_INT, 0f, length.toFloat(), pos.toFloat())
        if (canSeek) {
            i.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_FORWARD)
            i.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_BACKWARD)
        }
    }

    override fun performAccessibilityAction(action: Int, args: Bundle?): Boolean {
        if (canSeek && (action == AccessibilityNodeInfo.ACTION_SCROLL_FORWARD || action == AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD)) {
            onSeek?.invoke((pos + if (action == AccessibilityNodeInfo.ACTION_SCROLL_FORWARD) 10_000 else -10_000).coerceIn(0, length))
            return true
        }
        return super.performAccessibilityAction(action, args)
    }
}

/** A thin row of dots filled to a percentage (battery, processor, memory). */
class DotBar(c: Context) : View(c) {
    var ink = 0xFFFFFFFF.toInt()
    var off = 0xFF1E1E1E.toInt()
    /** Shown in this colour instead when the value is past a limit. */
    var alarm: Int? = null
    var value = -1
        set(v) { if (field != v) { field = v; invalidate() } }
    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)

    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), (10 * d).toInt())

    override fun onDraw(c: Canvas) {
        val n = (width / (8 * d)).toInt().coerceAtLeast(1)
        val step = width.toFloat() / n
        val lit = if (value < 0) 0 else ceil(n * value / 100f).toInt()
        for (i in 0 until n) {
            p.color = if (i < lit) alarm ?: ink else off
            c.drawCircle(step * (i + .5f), height / 2f, 2.4f * d, p)
        }
    }
}
