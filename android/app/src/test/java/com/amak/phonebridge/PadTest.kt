package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class PadMotionTest {
    private fun total(hz: Int, dpPerMs: Float, ms: Int): Int {
        val m = PadMotion()
        m.start()
        var sum = 0
        val dt = 1000f / hz
        var at = 0f
        var last = 0L
        while (at < ms) {
            at += dt
            sum += m.move(dpPerMs * dt, 0f, at.toLong() - last).first
            last = at.toLong()
        }
        return sum
    }

    @Test fun feelsTheSameAt60And120Hz() {
        for (v in listOf(0.1f, 0.5f, 1.5f)) {
            val a = total(60, v, 500)
            val b = total(120, v, 500)
            assertTrue("$v: $a and $b", abs(a - b) <= maxOf(6f, a * 0.08f))
        }
    }

    @Test fun tinyMovementsAddUp() {
        val m = PadMotion()
        var sum = 0
        repeat(100) { sum += m.move(0.1f, 0f, 8).first }
        assertTrue("$sum", sum in 12..14) // 10 dp at the slow gain
    }

    @Test fun fasterGoesFurther() = assertTrue(PadMotion.gain(2f) > 2 * PadMotion.gain(0.1f))
}

class PadOutTest {
    private fun mouse(dx: Int, dy: Int) = JSONObject().put("t", "mouse").put("dx", dx).put("dy", dy)

    @Test fun movesWaitingAddUpAndLoseNothing() {
        val p = PadOut()
        assertTrue(p.add(mouse(3, 4)))
        repeat(50) { assertFalse(p.add(mouse(2, -1))) }
        val l = p.take()
        assertEquals(1, l.size)
        assertEquals(103, l[0].getInt("dx"))
        assertEquals(-46, l[0].getInt("dy"))
        assertTrue(p.add(mouse(1, 1)))
    }

    @Test fun aClickKeepsItsPlace() {
        val p = PadOut()
        p.add(mouse(1, 0)); p.add(JSONObject().put("t", "click").put("b", "left")); p.add(mouse(2, 0)); p.add(mouse(3, 0))
        assertEquals(listOf("mouse", "click", "mouse"), p.take().map { it.getString("t") })
    }
}

class PadGestureTest : PadGesture.Out {
    private val log = ArrayList<String>()
    private var due: Long? = null
    private var dx = 0f
    private var sy = 0f
    private val g = PadGesture(this)
    private fun once(s: String) { if (log.lastOrNull() != s) log.add(s) }
    override fun move(dx: Float, dy: Float, ms: Long) { this.dx += dx; once("move") }
    override fun moveStart() {}
    override fun button(b: String, down: Boolean) { log.add(b + if (down) "+" else "-") }
    override fun click(b: String) { log.add("click $b") }
    override fun scroll(dx: Float, dy: Float) { sy += dy; once("scroll") }
    override fun glide(vx: Float, vy: Float) { log.add("glide") }
    override fun stopGlide() {}
    override fun zoom(d: Float) = once("zoom")
    override fun action(g: String) { log.add(g) }
    override fun dragging(on: Boolean) {}
    override fun timer(ms: Long?) { due = ms }
    private fun p(vararg xy: Float) = xy.toList().chunked(2).mapIndexed { i, a -> PadGesture.P(i, a[0], a[1]) }
    private fun ran() { if (due != null) { due = null; g.timer() } }

    @Test fun aTapClicksOnce() {
        g.down(p(50f, 50f), 0); g.move(p(52f, 51f), 30); g.up(p(), 90); ran()
        assertEquals(listOf("left+", "left-"), log)
    }
    @Test fun twoTapsAreADoubleClick() {
        g.down(p(50f, 50f), 0); g.up(p(), 80); g.down(p(51f, 50f), 180); g.up(p(), 250); ran()
        assertEquals(listOf("left+", "left-", "click left"), log)
    }
    @Test fun tapThenDragHoldsTheButton() {
        g.down(p(50f, 50f), 0); g.up(p(), 80); g.down(p(50f, 50f), 180)
        g.move(p(70f, 50f), 200); g.move(p(90f, 50f), 208); g.up(p(), 220); ran()
        assertEquals(listOf("left+", "move", "left-"), log)
    }
    @Test fun holdThenDrag() {
        g.down(p(50f, 50f), 0); ran(); g.move(p(60f, 50f), 500); g.up(p(), 520)
        assertEquals(listOf("left+", "move", "left-"), log)
    }
    @Test fun aDragIgnoresAnotherFinger() {
        g.down(p(50f, 50f), 0); ran(); g.down(p(50f, 50f, 200f, 200f), 500); g.move(p(55f, 50f, 200f, 200f), 508)
        assertEquals(5f, dx, 0.01f)
        g.up(p(55f, 50f), 520)
        assertEquals("move", log.last()) // the finger dragging is still down
        g.up(p(), 530)
        assertEquals("left-", log.last())
    }
    @Test fun theDraggingFingerLeavingFirstDropsIt() {
        g.down(p(50f, 50f), 0); ran(); g.down(p(50f, 50f, 200f, 200f), 500)
        g.up(listOf(PadGesture.P(1, 200f, 200f)), 520)
        assertEquals("left-", log.last())
        g.move(listOf(PadGesture.P(1, 260f, 200f)), 540); g.up(p(), 560)
        assertEquals("left-", log.last())
    }
    @Test fun movingOnlyMoves() {
        g.down(p(0f, 0f), 0); for (i in 1..20) g.move(p(i * 4f, 0f), i * 8L); g.up(p(), 170); ran()
        assertEquals(listOf("move"), log)
        assertTrue(dx >= 70f)
    }
    @Test fun twoFingersScrollAndGlide() {
        g.down(p(0f, 0f), 0); g.down(p(0f, 0f, 60f, 0f), 10)
        for (i in 1..10) g.move(p(0f, i * 6f, 60f, i * 6f), 10 + i * 8L)
        g.up(p(0f, 60f), 95); g.up(p(), 110)
        assertEquals(listOf("scroll", "glide"), log)
        assertTrue(sy > 40f)
    }
    @Test fun stoppingFirstMeansNoGlide() {
        g.down(p(0f, 0f), 0); g.down(p(0f, 0f, 60f, 0f), 10)
        for (i in 1..10) g.move(p(0f, i * 6f, 60f, i * 6f), 10 + i * 8L)
        g.up(p(0f, 60f), 400); g.up(p(), 410)
        assertEquals(listOf("scroll"), log)
    }
    @Test fun twoFingerTapIsTheRightButton() {
        g.down(p(0f, 0f), 0); g.down(p(0f, 0f, 60f, 0f), 10); g.up(p(0f, 0f), 90); g.up(p(), 100)
        assertEquals(listOf("click right"), log)
    }
    @Test fun pinchZooms() {
        g.down(p(0f, 0f), 0); g.down(p(0f, 0f, 60f, 0f), 10)
        for (i in 1..10) g.move(p(-i * 5f, 0f, 60f + i * 5f, 0f), 10 + i * 8L)
        g.up(p(0f, 0f), 120); g.up(p(), 130)
        assertEquals(listOf("zoom"), log)
    }
    @Test fun threeFingers() {
        g.down(p(0f, 0f), 0); g.down(p(0f, 0f, 50f, 0f), 5); g.down(p(0f, 0f, 50f, 0f, 100f, 0f), 10)
        g.move(p(0f, -60f, 50f, -60f, 100f, -60f), 60); g.move(p(0f, -120f, 50f, -120f, 100f, -120f), 90); g.up(p(), 100)
        g.down(p(0f, 0f), 1000); g.down(p(0f, 0f, 50f, 0f), 1005); g.down(p(0f, 0f, 50f, 0f, 100f, 0f), 1010)
        g.up(p(0f, 0f, 50f, 0f), 1080); g.up(p(0f, 0f), 1090); g.up(p(), 1100)
        assertEquals(listOf("task_view", "click middle"), log)
    }
    @Test fun losingTheTouchLetsGo() {
        g.down(p(0f, 0f), 0); ran(); g.cancel()
        assertEquals(listOf("left+", "left-"), log)
    }
    @Test fun closingJustAfterATapLetsGo() {
        g.down(p(0f, 0f), 0); g.up(p(), 50); g.cancel()
        assertEquals(listOf("left+", "left-"), log)
    }
}
