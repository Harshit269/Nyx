package com.amak.phonebridge

import org.json.JSONObject
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.hypot
import kotlin.math.roundToInt

/**
 * Finger movement (dp) to pointer steps. The finger's real speed decides how far the pointer goes
 * (a slow finger stays precise, a swipe crosses the screen), so it feels the same at any refresh
 * rate, and the parts of a step too small to send yet are kept for the next.
 */
class PadMotion(var speed: Float = 1f) {
    private var v = 0f
    private var restX = 0f
    private var restY = 0f

    fun start() { v = 0f; restX = 0f; restY = 0f }

    /** @return the whole steps to send now (often 0 when moving very slowly). */
    fun move(dx: Float, dy: Float, ms: Long): Pair<Int, Int> {
        val dt = ms.coerceIn(1, 100).toFloat()
        val now = hypot(dx, dy) / dt
        v += (now - v) * (1 - exp(-dt / 18f)) // one jumpy sample doesn't make a jumpy pointer
        restX += dx * gain(v) * speed
        restY += dy * gain(v) * speed
        val x = restX.roundToInt()
        val y = restY.roundToInt()
        restX -= x; restY -= y
        return x to y
    }

    companion object {
        /** @param v dp per ms. */
        fun gain(v: Float): Float { val q = v * v; return 1.25f + 3.2f * q / (q + 0.9f) }
    }
}

/**
 * What waits to go to the laptop from the mousepad. Moves that can't go out yet add up into one
 * (and scrolling likewise), so a slow link makes bigger steps, never a queue of old ones; nothing
 * changes places with a click or a key.
 */
class PadOut {
    private val waiting = ArrayList<JSONObject>()

    /** @return true when nothing was waiting: the caller arranges for [take]. */
    @Synchronized
    fun add(o: JSONObject): Boolean {
        val last = waiting.lastOrNull()
        val t = o.optString("t")
        if (last != null && last.optString("t") == t) when (t) {
            "mouse", "scroll" -> { last.put("dx", last.optInt("dx") + o.optInt("dx")).put("dy", last.optInt("dy") + o.optInt("dy")); return false }
            "pad" -> if (last.optInt("b") == o.optInt("b")) { waiting[waiting.size - 1] = o; return false } // no press is skipped
            "zoom" -> { last.put("d", last.optInt("d") + o.optInt("d")); return false }
        }
        waiting.add(o)
        return waiting.size == 1
    }

    @Synchronized
    fun take(): List<JSONObject> = ArrayList(waiting).also { waiting.clear() }
}

/** Scrolling that carries on after the fingers leave, slowing down; dp per ms in, dp out. */
class Glide(private var vx: Float, private var vy: Float) {
    var over = hypot(vx, vy) < 0.15f
        private set

    fun step(ms: Long): Pair<Float, Float> {
        val dt = ms.coerceIn(1, 50).toFloat()
        val out = vx * dt to vy * dt
        val k = exp(-dt / 320f)
        vx *= k; vy *= k
        if (abs(vx) < 0.03f && abs(vy) < 0.03f) over = true
        return out
    }
}
