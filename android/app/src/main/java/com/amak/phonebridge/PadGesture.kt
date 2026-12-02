package com.amak.phonebridge

import kotlin.math.abs
import kotlin.math.hypot

/**
 * Fingers on the mousepad to what they mean. Plain Kotlin with the clock handed in, so every
 * gesture can be tested. Distances are dp, times ms.
 *
 * One finger moves, tap clicks, tap-then-drag or press-and-hold drags; two scroll, pinch or tap
 * for the right button; three tap for the middle button, or swipe to switch windows.
 */
class PadGesture(private val out: Out) {
    interface Out {
        fun move(dx: Float, dy: Float, ms: Long)
        fun moveStart()
        fun button(b: String, down: Boolean)
        fun click(b: String)
        fun scroll(dx: Float, dy: Float)
        fun glide(vx: Float, vy: Float)
        fun stopGlide()
        fun zoom(d: Float)
        fun action(g: String)
        fun dragging(on: Boolean)
        /** Call [timer] after this long; a new request replaces it, null cancels. */
        fun timer(ms: Long?)
    }

    class P(val id: Int, val x: Float, val y: Float)

    private enum class S { IDLE, ONE, MOVE, DRAG, TWO, SCROLL, ZOOM, THREE, REST }

    private var s = S.IDLE
    private var downAt = 0L
    private var lastAt = 0L
    private var startX = 0f
    private var startY = 0f
    private var x = 0f
    private var y = 0f
    private var first = 0 // the finger a drag follows
    private var span0 = 0f
    private var span = 0f
    private var vx = 0f
    private var vy = 0f
    /** The left button is down: a tap that may turn into a drag, or a drag. */
    private var held = false
    private var tapAt = 0L
    private var tapX = 0f
    private var tapY = 0f

    private fun cx(ps: List<P>): Float { var n = 0f; for (p in ps) n += p.x; return n / ps.size }
    private fun cy(ps: List<P>): Float { var n = 0f; for (p in ps) n += p.y; return n / ps.size }
    private fun spanOf(ps: List<P>) = if (ps.size < 2) 0f else hypot(ps[0].x - ps[1].x, ps[0].y - ps[1].y)

    private fun release() {
        if (!held) return
        held = false
        out.button("left", false)
    }

    /** A finger came down; [ps] is everything touching now. */
    fun down(ps: List<P>, t: Long) {
        out.stopGlide()
        when (ps.size) {
            1 -> {
                out.timer(null)
                first = ps[0].id
                val again = held && t - tapAt < TAP_DRAG && hypot(ps[0].x - tapX, ps[0].y - tapY) < 40f
                if (!again) release()
                s = S.ONE
                downAt = t
                out.moveStart()
                if (!held) out.timer(HOLD)
            }
            2 -> if (s == S.ONE || s == S.MOVE) {
                out.timer(null)
                release()
                if (s == S.MOVE) downAt = t - TAP - 1 // the first finger was busy: not a tap
                s = S.TWO
                span0 = spanOf(ps); span = span0
            }
            3 -> if (s == S.TWO || (s == S.SCROLL && t - downAt < 200)) s = S.THREE
            else -> if (s != S.DRAG) s = S.REST
        }
        if (s == S.DRAG) return // extra fingers don't disturb a drag
        x = cx(ps); y = cy(ps)
        startX = x; startY = y; lastAt = t; vx = 0f; vy = 0f
    }

    fun move(ps: List<P>, t: Long) {
        val drag = if (s == S.DRAG) ps.firstOrNull { it.id == first } ?: return else null
        val nx = drag?.x ?: cx(ps)
        val ny = drag?.y ?: cy(ps)
        val dx = nx - x
        val dy = ny - y
        val far = hypot(nx - startX, ny - startY)
        val ms = t - lastAt
        when (s) {
            S.ONE -> {
                if (far < SLOP) return // a tap may wobble
                out.timer(null)
                if (held) { s = S.DRAG; out.dragging(true) } else s = S.MOVE
                out.moveStart()
            }
            S.MOVE, S.DRAG -> out.move(dx, dy, ms)
            S.TWO -> {
                val sp = spanOf(ps)
                if (abs(sp - span0) > 22f && abs(sp - span0) > far * 1.3f) { s = S.ZOOM; span = sp }
                else if (far > SLOP) s = S.SCROLL
                else return
            }
            S.SCROLL -> {
                out.scroll(dx, dy)
                if (ms > 0) { vx += (dx / ms - vx) * 0.4f; vy += (dy / ms - vy) * 0.4f }
            }
            S.ZOOM -> { val sp = spanOf(ps); out.zoom(sp - span); span = sp }
            S.THREE -> {
                if (far < 45f) return
                val mx = nx - startX
                val my = ny - startY
                if (abs(mx) > abs(my)) out.action(if (mx > 0) "app_next" else "app_prev")
                else if (my < 0) out.action("task_view")
                s = S.REST
            }
            else -> {}
        }
        x = nx; y = ny; lastAt = t
    }

    /** A finger left; [ps] is what still touches. */
    fun up(ps: List<P>, t: Long) {
        if (s == S.DRAG) {
            if (ps.any { it.id == first }) return
            release()
            out.dragging(false)
            s = S.REST // any other finger still down does nothing until it lifts
        }
        if (s == S.SCROLL) {
            // fingers that stopped before lifting don't glide
            if (t - lastAt < 60) out.glide(vx, vy)
            s = S.REST
        }
        if (s == S.ZOOM || (s == S.MOVE && ps.isNotEmpty())) s = S.REST
        if (ps.isNotEmpty()) return
        out.timer(null)
        val tap = t - downAt < TAP
        when (s) {
            S.ONE -> if (held) { release(); out.click("left") } // a double tap
            else if (tap) {
                // down now, and up shortly: unless this becomes a drag
                held = true
                tapAt = t; tapX = x; tapY = y
                out.button("left", true)
                out.timer(TAP_DRAG)
            }
            S.TWO -> if (tap) out.click("right")
            S.THREE -> if (tap) out.click("middle")
            else -> {}
        }
        s = S.IDLE
    }

    /** The time asked for is up: a tap that stayed a tap, or a finger held still. */
    fun timer() {
        if (s == S.IDLE) { release(); return }
        if (s != S.ONE || held) return
        s = S.DRAG
        held = true
        out.button("left", true)
        out.dragging(true)
    }

    /** Everything lets go: something else took the touch, or the screen is closing. */
    fun cancel() {
        out.timer(null)
        out.stopGlide()
        release()
        if (s == S.DRAG) out.dragging(false)
        s = S.IDLE
    }

    companion object {
        const val SLOP = 5f
        const val TAP = 260L
        const val HOLD = 450L
        const val TAP_DRAG = 170L
    }
}
