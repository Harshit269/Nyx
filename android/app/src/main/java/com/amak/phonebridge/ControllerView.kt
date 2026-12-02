package com.amak.phonebridge

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.Typeface
import android.os.Build
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import kotlin.math.hypot

/** Draws the controller and hands [PadDesk] the fingers. */
@SuppressLint("ViewConstructor")
internal class ControllerView(c: Context, private val pal: MainActivity.Palette, private val changed: (PadDesk.State) -> Unit) : View(c) {
    private val d = resources.displayMetrics.density
    val desk = PadDesk()
    var ps = false
        set(v) { field = v; place() }
    var size = 1f
        set(v) { field = v; place() }
    /** A click under the thumb on each press. */
    var buzz = true
    /** Shown in the middle. */
    var note = ""
        set(v) { if (field != v) { field = v; invalidate() } }

    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
    private val type = Paint(Paint.ANTI_ALIAS_FLAG).apply { textAlign = Paint.Align.CENTER; typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL) }
    private val box = RectF()
    private val path = Path()
    private var now = PadDesk.State()

    init { contentDescription = "Game controller"; isHapticFeedbackEnabled = true }

    // Screen edges that the camera or rounded corners take are left out of the layout.
    private var ox = 0f
    private fun place() {
        if (width == 0) return
        ox = maxOf(paddingLeft, paddingRight).toFloat()
        desk.parts = PadDesk.layout(ps, (width - 2 * ox) / d, height / d, size)
        report()
    }

    override fun onSizeChanged(w: Int, h: Int, ow: Int, oh: Int) { super.onSizeChanged(w, h, ow, oh); place() }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        super.onLayout(changed, l, t, r, b)
        if (Build.VERSION.SDK_INT >= 29) { // the back swipe stays off the thumbs
            val w = (40 * d).toInt()
            systemGestureExclusionRects = listOf(Rect(0, 0, w, height), Rect(width - w, 0, width, height))
        }
    }

    fun letGo() { desk.clear(); report() }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        fun x(i: Int) = (e.getX(i) - ox) / d
        fun y(i: Int) = e.getY(i) / d
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> desk.down(e.getPointerId(e.actionIndex), x(e.actionIndex), y(e.actionIndex))
            MotionEvent.ACTION_MOVE -> for (i in 0 until e.pointerCount) desk.move(e.getPointerId(i), x(i), y(i))
            MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> desk.up(e.getPointerId(e.actionIndex))
            MotionEvent.ACTION_CANCEL -> desk.clear()
        }
        report()
        return true
    }

    private fun report() {
        val s = desk.state()
        if (buzz && ((s.b and now.b.inv()) != 0 || (s.lt > 0 && now.lt == 0) || (s.rt > 0 && now.rt == 0)))
            performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
        if (s != now) { now = s; changed(s) }
        postInvalidateOnAnimation()
    }

    // ------------------------------------------------------------------ looks

    override fun onDraw(c: Canvas) {
        dots(c)
        c.save()
        c.translate(ox, 0f)
        c.scale(d, d)
        for (p in desk.parts) when (p.kind) {
            PadDesk.Kind.STICK -> stick(c, p)
            PadDesk.Kind.DPAD -> dpad(c, p)
            PadDesk.Kind.FACE -> face(c, p)
            PadDesk.Kind.TRIGGER -> {
                val v = if (p.id == "lt") now.lt else now.rt
                pill(c, p, false)
                if (v > 0) {
                    c.save()
                    c.clipRect(p.x - p.w / 2, p.y - p.h / 2, p.x + p.w / 2, p.y - p.h / 2 + p.h * v / 255f)
                    pill(c, p, true)
                    c.restore()
                }
                say(c, name(p.id), p, v > 140)
            }
            PadDesk.Kind.BUTTON -> { val on = now.b and p.bit != 0; pill(c, p, on); mark(c, p, on) }
        }
        if (note.isNotEmpty()) {
            type.textSize = 12.5f; type.color = pal.text2
            val lines = note.split('\n')
            val top = desk.parts.firstOrNull { it.id == "back" }?.let { it.y + it.h / 2 + 24 } ?: 160f
            lines.forEachIndexed { i, s -> c.drawText(s, (width - 2 * ox) / d / 2, top + i * 17, type) }
        }
        c.restore()
    }

    private fun dots(c: Canvas) {
        fill.color = pal.dotOff
        val step = 22 * d
        var y = step / 2
        while (y < height) { var x = step / 2; while (x < width) { c.drawCircle(x, y, 1.1f * d, fill); x += step }; y += step }
    }

    private fun pill(c: Canvas, p: PadDesk.Part, on: Boolean) {
        box.set(p.x - p.w / 2, p.y - p.h / 2, p.x + p.w / 2, p.y + p.h / 2)
        val r = if (p.w == p.h) p.h / 2 else minOf(p.h / 2, 22f)
        fill.color = if (on) pal.ink else pal.tile
        c.drawRoundRect(box, r, r, fill)
        line.color = pal.line; line.strokeWidth = 1f
        if (!on) c.drawRoundRect(box, r, r, line)
    }

    private fun disc(c: Canvas, x: Float, y: Float, r: Float, on: Boolean, base: Int = pal.tile) {
        fill.color = if (on) pal.ink else base
        c.drawCircle(x, y, r, fill)
        line.color = pal.line; line.strokeWidth = 1f
        if (!on) c.drawCircle(x, y, r, line)
    }

    private fun stick(c: Canvas, p: PadDesk.Part) {
        val h = desk.hands.values.firstOrNull { it.part === p }
        val pushed = now.b and (if (p.id == "ls") PadDesk.L3 else PadDesk.R3) != 0
        val x = h?.cx ?: p.x
        val y = h?.cy ?: p.y
        disc(c, x, y, p.w / 2, false)
        var dx = (h?.x ?: x) - x
        var dy = (h?.y ?: y) - y
        val far = hypot(dx, dy)
        val most = p.w / 2 * 0.62f
        if (far > most) { dx *= most / far; dy *= most / far }
        disc(c, x + dx, y + dy, p.w * 0.27f, h != null || pushed, pal.tile2)
        fill.color = if (h != null || pushed) pal.onInk else pal.text2
        for (i in -1..1) for (j in -1..1) c.drawCircle(x + dx + i * 7, y + dy + j * 7, 1.3f, fill)
    }

    private fun dpad(c: Canvas, p: PadDesk.Part) {
        disc(c, p.x, p.y, p.w / 2, false)
        val a = p.w * 0.145f
        val far = p.w * 0.42f
        fun arm(bit: Int, l: Float, t: Float, r: Float, b: Float) {
            box.set(p.x + l, p.y + t, p.x + r, p.y + b)
            fill.color = if (now.b and bit != 0) pal.ink else pal.tile2
            c.drawRoundRect(box, 7f, 7f, fill)
        }
        val gap = a * 1.05f
        arm(PadDesk.UP, -a, -far, a, -gap); arm(PadDesk.DOWN, -a, gap, a, far)
        arm(PadDesk.LEFT, -far, -a, -gap, a); arm(PadDesk.RIGHT, gap, -a, far, a)
    }

    private fun face(c: Canvas, p: PadDesk.Part) {
        for ((bit, fx, fy) in PadDesk.FACE) {
            val x = p.x + fx * p.w
            val y = p.y + fy * p.w
            val r = PadDesk.FACE_R * p.w
            val on = now.b and bit != 0
            disc(c, x, y, r, on)
            val ink = if (on) pal.onInk else pal.ink
            if (!ps) {
                type.color = ink; type.textSize = r * 0.85f
                c.drawText(when (bit) { PadDesk.A -> "A"; PadDesk.B -> "B"; PadDesk.X -> "X"; else -> "Y" }, x, y + r * 0.3f, type)
            } else {
                line.color = ink; line.strokeWidth = 2f
                val k = r * 0.36f
                when (bit) {
                    PadDesk.A -> { c.drawLine(x - k, y - k, x + k, y + k, line); c.drawLine(x - k, y + k, x + k, y - k, line) }
                    PadDesk.B -> c.drawCircle(x, y, k * 1.1f, line)
                    PadDesk.X -> c.drawRect(x - k, y - k, x + k, y + k, line)
                    else -> { path.reset(); path.moveTo(x, y - k * 1.15f); path.lineTo(x + k * 1.15f, y + k * 0.85f); path.lineTo(x - k * 1.15f, y + k * 0.85f); path.close(); c.drawPath(path, line) }
                }
            }
        }
    }

    private fun name(id: String) = when (id) {
        "lt" -> if (ps) "L2" else "LT"; "rt" -> if (ps) "R2" else "RT"
        "lb" -> if (ps) "L1" else "LB"; "rb" -> if (ps) "R1" else "RB"
        "l3" -> "L3"; "r3" -> "R3"; else -> ""
    }

    private fun say(c: Canvas, s: String, p: PadDesk.Part, on: Boolean) {
        type.color = if (on) pal.onInk else pal.ink
        type.textSize = minOf(p.h * 0.34f, 16f)
        c.drawText(s, p.x, p.y + type.textSize * 0.36f, type)
    }

    /** The small buttons' marks, drawn: menu lines, two windows, the dot of Guide. */
    private fun mark(c: Canvas, p: PadDesk.Part, on: Boolean) {
        val ink = if (on) pal.onInk else pal.text2
        line.color = ink; line.strokeWidth = 1.8f
        when (p.id) {
            "start" -> for (i in -1..1) c.drawLine(p.x - 6, p.y + i * 4.5f, p.x + 6, p.y + i * 4.5f, line)
            "back" -> if (ps) { for (i in -1..1) c.drawLine(p.x + i * 5, p.y + 4, p.x + i * 7.5f, p.y - 4, line) }
                else { c.drawRect(p.x - 6.5f, p.y - 5.5f, p.x + 2.5f, p.y + 2f, line); c.drawRect(p.x - 2.5f, p.y - 2f, p.x + 6.5f, p.y + 5.5f, line) }
            "guide" -> { fill.color = if (on) pal.onInk else pal.red; c.drawCircle(p.x, p.y, 4.5f, fill) }
            "touch" -> {}
            else -> say(c, name(p.id), p, on)
        }
    }
}
