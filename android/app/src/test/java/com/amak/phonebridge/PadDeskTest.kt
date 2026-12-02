package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs
import kotlin.math.hypot

class PadDeskTest {
    private fun desk(ps: Boolean = false, w: Float = 933f, h: Float = 420f) = PadDesk().also { it.parts = PadDesk.layout(ps, w, h) }
    private fun PadDesk.part(id: String) = parts.first { it.id == id }

    @Test fun `xbox sticks are staggered, playstation's are level`() {
        val x = desk(); val p = desk(true)
        assertTrue(x.part("ls").y < x.part("rs").y - 50)
        assertTrue(x.part("ls").x < x.part("dpad").x)
        assertEquals(p.part("ls").y, p.part("rs").y, 0.01f)
        assertEquals(p.part("ls").x, 933f - p.part("rs").x, 0.01f)
        assertTrue(p.part("dpad").y < p.part("ls").y - 50)
        assertTrue(p.parts.any { it.id == "touch" } && x.parts.none { it.id == "touch" })
    }

    @Test fun `nothing overlaps or leaves the screen, on any phone and size`() {
        for (ps in listOf(false, true)) for ((w, h) in listOf(933f to 420f, 640f to 360f, 800f to 360f, 960f to 400f, 1280f to 800f)) for (size in listOf(0.8f, 1f, 1.15f)) {
            val l = PadDesk.layout(ps, w, h, size)
            for (a in l) {
                assertTrue("$ps $w $h ${a.id}", a.x - a.w / 2 >= 0 && a.x + a.w / 2 <= w && a.y - a.h / 2 >= 0 && a.y + a.h / 2 <= h)
                for (b in l) if (a !== b) {
                    val aRound = a.w == a.h; val bRound = b.w == b.h
                    val apart = if (aRound && bRound) hypot(a.x - b.x, a.y - b.y) >= (a.w + b.w) / 2
                    else if (aRound || bRound) {
                        val c = if (aRound) a else b; val r = if (aRound) b else a
                        hypot(maxOf(0f, abs(c.x - r.x) - r.w / 2), maxOf(0f, abs(c.y - r.y) - r.h / 2)) >= c.w / 2
                    } else abs(a.x - b.x) >= (a.w + b.w) / 2 || abs(a.y - b.y) >= (a.h + b.h) / 2
                    assertTrue("ps=$ps $w x $h size $size: ${a.id} and ${b.id}", apart)
                }
            }
        }
    }

    @Test fun `sticks reach every way and rest at zero`() {
        assertEquals(0 to 0, PadDesk.axes(0.03f, -0.03f))
        assertEquals(32767 to 0, PadDesk.axes(1.5f, 0f))
        assertEquals(0 to 32767, PadDesk.axes(0f, -1f)) // up
        assertEquals(0 to -32767, PadDesk.axes(0f, 3f))
    }

    @Test fun `eight ways on the d-pad`() {
        fun d(x: Int, y: Int) = PadDesk.dpad(x.toFloat(), y.toFloat(), 60f)
        assertEquals(PadDesk.RIGHT, d(40, 0)); assertEquals(PadDesk.DOWN, d(0, 40)); assertEquals(PadDesk.LEFT, d(-40, 0)); assertEquals(PadDesk.UP, d(0, -40))
        assertEquals(PadDesk.UP or PadDesk.LEFT, d(-30, -30)); assertEquals(PadDesk.DOWN or PadDesk.RIGHT, d(30, 30))
        assertEquals(0, d(3, 3))
    }

    @Test fun `several fingers at once`() {
        val d = desk()
        val ls = d.part("ls"); val rt = d.part("rt"); val lb = d.part("lb"); val f = d.part("face")
        d.down(0, ls.x, ls.y); d.move(0, ls.x + 200, ls.y)
        d.down(1, rt.x, rt.y); d.down(2, lb.x, lb.y); d.down(3, f.x, f.y + f.w * 0.31f)
        assertEquals(PadDesk.State(PadDesk.LB or PadDesk.A, 0, 255, 32767, 0, 0, 0), d.state())
        d.up(0); d.up(1); d.up(2); d.up(3)
        assertEquals(PadDesk.State(), d.state())
    }

    @Test fun `each face button, and two between them`() {
        val d = desk(); val f = d.part("face")
        for ((bit, x, y) in PadDesk.FACE) { d.down(0, f.x + x * f.w, f.y + y * f.w); assertEquals(bit, d.state().b); d.up(0) }
        d.down(0, f.x + 0.2f * f.w, f.y + 0.2f * f.w)
        assertEquals(PadDesk.A or PadDesk.B, d.state().b)
        d.move(0, f.x, f.y); assertEquals(1, Integer.bitCount(d.state().b)) // the very middle isn't four
    }

    @Test fun `a thumb that lands off the middle starts at rest`() {
        val d = desk(); val s = d.part("rs")
        d.down(5, s.x + 20, s.y - 15); assertEquals(0, d.state().rx)
        d.floating = false; d.up(5); d.down(5, s.x + 30, s.y); assertTrue(d.state().rx > 10000)
    }

    @Test fun `sliding triggers`() {
        val d = desk(); val t = d.part("lt"); d.slideTriggers = true
        d.down(0, t.x, t.y); val soft = d.state().lt
        d.move(0, t.x, t.y + 300); assertTrue(soft in 40..120); assertEquals(255, d.state().lt)
    }

    @Test fun `waiting states merge but no press is skipped`() {
        val o = PadOut()
        fun pad(b: Int, lx: Int) = JSONObject().put("t", "pad").put("b", b).put("lx", lx)
        o.add(pad(0, 1)); o.add(pad(0, 2)); o.add(pad(1, 2)); o.add(pad(0, 3)); o.add(pad(0, 4))
        assertEquals(listOf(0 to 2, 1 to 2, 0 to 4), o.take().map { it.getInt("b") to it.getInt("lx") })
    }
}
