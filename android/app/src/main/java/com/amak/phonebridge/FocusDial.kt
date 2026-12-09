package com.amak.phonebridge

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin

/**
 * How long to focus, as a ring of dots: drag a finger round it like a kitchen timer. The steps
 * grow as the time does (five minutes up to two hours, then a quarter, a half, and whole hours
 * up to a day), so short times stay exact and a whole day still fits one ring. The lit dots are
 * the time, the red one is where your finger is. A small tick under the finger at every step.
 */
class FocusDial(c: Context) : View(c) {
    companion object {
        const val STEP = 5
        const val MAX = 24 * 60
        /** Every length the dial can stop at, in order. */
        val VALUES: IntArray = ((5..120 step 5) + (135..240 step 15) + (270..480 step 30) + (540..MAX step 60)).toIntArray()
        private val DOTS = VALUES.size
        /** Bigger dots at these, like the hours on a clock face. */
        private val MARKS = setOf(60, 120, 240, 480, 720, MAX)

        /** The nearest length the dial can show. */
        fun snap(m: Int): Int = VALUES.minByOrNull { kotlin.math.abs(it - m) }!!

        /** "45 min", "1 h", "1 h 30 min". */
        fun label(mins: Int): String = when {
            mins < 60 -> "$mins min"
            mins % 60 == 0 -> "${mins / 60} h"
            else -> "${mins / 60} h ${mins % 60} min"
        }

        /** The middle of the dial: "45" or "1:30" (or "24:00"). */
        fun big(mins: Int): String = if (mins < 60) "$mins" else "${mins / 60}:${(mins % 60).toString().padStart(2, '0')}"

        /** A finger at [angle] (0 at the top, clockwise, 0..360) as minutes, held at the ends rather than jumping across. */
        fun minutesAt(angle: Float, was: Int): Int {
            var i = (angle / 360f * DOTS).roundToInt()
            if (i == 0) i = DOTS
            val wasAt = VALUES.indexOf(snap(was)) + 1
            // past the top: stay at whichever end you came from
            if (wasAt >= DOTS - 6 && i <= 6) return MAX
            if (wasAt <= 6 && i >= DOTS - 6) return VALUES[0]
            return VALUES[i.coerceIn(1, DOTS) - 1]
        }

        /** The next or previous length the dial can stop at. */
        fun step(m: Int, by: Int): Int = VALUES[(VALUES.indexOf(snap(m)) + by).coerceIn(0, DOTS - 1)]
    }

    var ink = 0xFFFFFFFF.toInt()
    var off = 0xFF2A2A2A.toInt()
    var red = 0xFFEB2F37.toInt()
    var minutes = 30
        set(v) { val c = snap(v); if (c != field) { field = c; invalidate() } }
    var onChange: ((Int) -> Unit)? = null

    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)

    init {
        isClickable = true
        contentDescription = "How long"
    }

    override fun onMeasure(w: Int, h: Int) {
        val size = min(MeasureSpec.getSize(w), (280 * d).toInt())
        setMeasuredDimension(size, size)
    }

    override fun onDraw(c: Canvas) {
        val cx = width / 2f; val cy = height / 2f
        val ring = min(cx, cy) - 14 * d
        val lit = VALUES.indexOf(minutes) + 1
        for (i in 0 until DOTS) {
            val a = Math.toRadians((i + 1) * 360.0 / DOTS - 90)
            val x = cx + (ring * cos(a)).toFloat()
            val y = cy + (ring * sin(a)).toFloat()
            val on = i < lit
            val head = i == lit - 1
            p.color = if (head) red else if (on) ink else off
            // every hour a slightly larger dot, so the ring reads like a clock face
            val r = if (head) 7.5f * d else if (VALUES[i] in MARKS) 4.2f * d else 3.2f * d
            c.drawCircle(x, y, r, p)
        }
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_MOVE -> {
                parent?.requestDisallowInterceptTouchEvent(true) // not a scroll of the sheet
                val ang = (Math.toDegrees(atan2((e.y - height / 2f).toDouble(), (e.x - width / 2f).toDouble())) + 90 + 360) % 360
                val m = minutesAt(ang.toFloat(), minutes)
                if (m != minutes) {
                    minutes = m
                    performHapticFeedback(if (m % 60 == 0) HapticFeedbackConstants.CONTEXT_CLICK else HapticFeedbackConstants.CLOCK_TICK)
                    onChange?.invoke(m)
                }
            }
            MotionEvent.ACTION_UP -> { parent?.requestDisallowInterceptTouchEvent(false); performClick() }
            MotionEvent.ACTION_CANCEL -> parent?.requestDisallowInterceptTouchEvent(false)
        }
        return true
    }

    override fun performClick(): Boolean { super.performClick(); return true }

    // a screen reader moves it five minutes at a time
    override fun onInitializeAccessibilityNodeInfo(info: android.view.accessibility.AccessibilityNodeInfo) {
        super.onInitializeAccessibilityNodeInfo(info)
        info.className = "android.widget.SeekBar"
        if (android.os.Build.VERSION.SDK_INT >= 30) info.stateDescription = label(minutes) else info.contentDescription = "How long: " + label(minutes)
        info.addAction(android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_FORWARD)
        info.addAction(android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_BACKWARD)
    }

    override fun performAccessibilityAction(action: Int, args: android.os.Bundle?): Boolean {
        val by = when (action) {
            android.view.accessibility.AccessibilityNodeInfo.ACTION_SCROLL_FORWARD -> 1
            android.view.accessibility.AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD -> -1
            else -> return super.performAccessibilityAction(action, args)
        }
        minutes = step(minutes, by)
        onChange?.invoke(minutes)
        announceForAccessibility(label(minutes))
        return true
    }
}

/** The two Focus lengths on Home (and the quick settings button's): yours to change, 30 minutes and an hour to start with. */
object FocusTimes {
    private fun prefs(c: Context) = c.getSharedPreferences("ui", Context.MODE_PRIVATE)
    fun first(c: Context) = clean(prefs(c).getInt("focusA", 30), 30)
    fun second(c: Context) = clean(prefs(c).getInt("focusB", 60), 60)
    fun set(c: Context, which: Int, mins: Int) =
        prefs(c).edit().putInt(if (which == 0) "focusA" else "focusB", clean(mins, if (which == 0) 30 else 60)).apply()
    /** A length the dial can show, from 5 minutes to a day; anything else is the default. */
    fun clean(m: Int, fallback: Int) = if (m in FocusDial.STEP..FocusDial.MAX) FocusDial.snap(m) else fallback
    /** Short, for a button: "30 min", "1 h", "1½ h" reads oddly, so "90 min" under two hours. */
    fun short(m: Int) = if (m < 60 || (m < 120 && m % 60 != 0) || m % 30 != 0) "$m min" else if (m % 60 == 0) "${m / 60} h" else "${m / 60}.5 h"
}
