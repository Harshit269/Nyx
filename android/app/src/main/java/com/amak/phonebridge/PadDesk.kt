package com.amak.phonebridge

import kotlin.math.PI
import kotlin.math.atan2
import kotlin.math.hypot
import kotlin.math.roundToInt

/**
 * The game controller's parts and what the fingers hold of them. Plain numbers in dp, no Android,
 * so it can be tested. Button bits are an Xbox controller's.
 */
class PadDesk {
    enum class Kind { BUTTON, TRIGGER, STICK, DPAD, FACE }

    /** One part: round (w = h = diameter) or a pill. [bit] is 0 for sticks, d-pad and triggers. */
    class Part(val id: String, val kind: Kind, val x: Float, val y: Float, val w: Float, val h: Float, val bit: Int = 0)

    companion object {
        const val UP = 1; const val DOWN = 2; const val LEFT = 4; const val RIGHT = 8
        const val START = 0x10; const val BACK = 0x20; const val L3 = 0x40; const val R3 = 0x80
        const val LB = 0x100; const val RB = 0x200; const val GUIDE = 0x400; const val TOUCH = 0x800
        const val A = 0x1000; const val B = 0x2000; const val X = 0x4000; const val Y = 0x8000
        /** Below this much of the way, a stick is at rest. */
        const val DEAD = 0.07f
        private val AROUND = intArrayOf(RIGHT, RIGHT or DOWN, DOWN, DOWN or LEFT, LEFT, LEFT or UP, UP, UP or RIGHT)

        /**
         * Where everything is. Xbox: left stick above the d-pad. PlayStation: d-pad above, both
         * sticks level below, and a touchpad button in the middle.
         */
        fun layout(ps: Boolean, w: Float, h: Float, size: Float = 1f): List<Part> {
            val u = minOf(h / 420f, w / 800f)
            val s = u * size
            val mid = w / 2
            val out = 150 * u
            val inn = 285 * u
            val high = 0.43f * h
            val low = h - 127 * u
            val l = ArrayList<Part>()
            fun stick(id: String, x: Float, y: Float) = l.add(Part(id, Kind.STICK, x, y, 124 * s, 124 * s))
            fun button(id: String, bit: Int, x: Float, y: Float, bw: Float, bh: Float) = l.add(Part(id, Kind.BUTTON, x, y, bw, bh, bit))
            l.add(Part("dpad", Kind.DPAD, if (ps) out else inn, if (ps) high else low, 136 * s, 136 * s))
            l.add(Part("face", Kind.FACE, w - out, high, 164 * s, 164 * s))
            stick("ls", if (ps) inn else out, if (ps) low else high)
            stick("rs", w - inn, low)
            val top = 36 * u
            l.add(Part("lt", Kind.TRIGGER, 78 * u, top, 112 * u, 52 * u))
            l.add(Part("rt", Kind.TRIGGER, w - 78 * u, top, 112 * u, 52 * u))
            button("lb", LB, 198 * u, top, 112 * u, 52 * u)
            button("rb", RB, w - 198 * u, top, 112 * u, 52 * u)
            if (ps) {
                button("touch", TOUCH, mid, 62 * u, 150 * u, 92 * u)
                button("back", BACK, mid - 62 * u, 138 * u, 52 * u, 34 * u)
                button("start", START, mid + 62 * u, 138 * u, 52 * u, 34 * u)
                button("guide", GUIDE, mid, 138 * u, 46 * u, 46 * u)
            } else {
                button("guide", GUIDE, mid, 52 * u, 54 * u, 54 * u)
                button("back", BACK, mid - 62 * u, 112 * u, 52 * u, 38 * u)
                button("start", START, mid + 62 * u, 112 * u, 52 * u, 38 * u)
            }
            button("l3", L3, mid - 100 * u, h - 28 * u, 52 * u, 38 * u)
            button("r3", R3, mid + 100 * u, h - 28 * u, 52 * u, 38 * u)
            return l
        }

        /** The four buttons of the face part: bit, dx, dy as parts of its size. */
        val FACE = listOf(Triple(Y, 0f, -0.31f), Triple(B, 0.31f, 0f), Triple(A, 0f, 0.31f), Triple(X, -0.31f, 0f))
        const val FACE_R = 0.185f

        /** A stick that far from its middle (1 = the rim), as the laptop's numbers; up is positive. */
        fun axes(dx: Float, dy: Float): Pair<Int, Int> {
            val far = hypot(dx, dy)
            if (far < DEAD) return 0 to 0
            val k = minOf(1f, (far - DEAD) / (1 - DEAD)) / far
            return (dx * k * 32767).roundToInt().coerceIn(-32767, 32767) to (-dy * k * 32767).roundToInt().coerceIn(-32767, 32767)
        }

        /** Eight ways. */
        fun dpad(dx: Float, dy: Float, reach: Float): Int {
            if (hypot(dx, dy) < reach * 0.22f) return 0
            val turn = atan2(dy, dx) / (2 * PI).toFloat() + 1f
            return AROUND[(turn * 8).roundToInt() % 8]
        }
    }

    data class State(val b: Int = 0, val lt: Int = 0, val rt: Int = 0, val lx: Int = 0, val ly: Int = 0, val rx: Int = 0, val ry: Int = 0)

    var parts: List<Part> = emptyList()
        set(v) { field = v; hands.clear() }
    /** A stick's middle is wherever the thumb lands. */
    var floating = true
    /** Triggers go down as far as the finger slides; otherwise all the way at once. */
    var slideTriggers = false

    /** What one finger is on: the part, where it landed and where it is. */
    class Hand(val part: Part, val x0: Float, val y0: Float, var x: Float, var y: Float, val cx: Float, val cy: Float)
    val hands = HashMap<Int, Hand>()

    fun down(id: Int, x: Float, y: Float) {
        val p = at(x, y) ?: return
        val float = floating && p.kind == Kind.STICK
        hands[id] = Hand(p, x, y, x, y, if (float) x else p.x, if (float) y else p.y)
    }

    fun move(id: Int, x: Float, y: Float) { hands[id]?.let { it.x = x; it.y = y } }
    fun up(id: Int) { hands.remove(id) }
    fun clear() = hands.clear()

    /** The part under a finger: exact ones first, then whichever round one is close enough. */
    private fun at(x: Float, y: Float): Part? {
        parts.firstOrNull { (it.kind == Kind.BUTTON || it.kind == Kind.TRIGGER) &&
            kotlin.math.abs(x - it.x) <= it.w / 2 + 5 && kotlin.math.abs(y - it.y) <= it.h / 2 + 5 }?.let { return it }
        return parts.filter { it.kind != Kind.BUTTON && it.kind != Kind.TRIGGER }
            .map { it to hypot(x - it.x, y - it.y) / (it.w / 2) }
            .filter { it.second <= 1.35f }.minByOrNull { it.second }?.first
    }

    fun state(): State {
        var b = 0; var lt = 0; var rt = 0
        var left = 0 to 0; var right = 0 to 0
        for (h in hands.values) when (h.part.kind) {
            Kind.BUTTON -> b = b or h.part.bit
            Kind.TRIGGER -> {
                val v = if (!slideTriggers) 255 else (70 + (h.y - h.y0) / (h.part.h * 1.4f) * 185).roundToInt().coerceIn(40, 255)
                if (h.part.id == "lt") lt = maxOf(lt, v) else rt = maxOf(rt, v)
            }
            Kind.STICK -> {
                val r = h.part.w / 2
                val a = axes((h.x - h.cx) / r, (h.y - h.cy) / r)
                if (h.part.id == "ls") left = a else right = a
            }
            Kind.DPAD -> b = b or dpad(h.x - h.part.x, h.y - h.part.y, h.part.w / 2)
            Kind.FACE -> b = b or face(h)
        }
        return State(b, lt, rt, left.first, left.second, right.first, right.second)
    }

    /** The nearest button, and its neighbour too when the thumb lies between the two. */
    private fun face(h: Hand): Int {
        val near = FACE.map { it.first to hypot(h.x - h.part.x - it.second * h.part.w, h.y - h.part.y - it.third * h.part.w) / h.part.w }.sortedBy { it.second }
        if (near[0].second > 0.42f) return 0
        return if (near[1].second - near[0].second < 0.045f && near[2].second - near[1].second > 0.1f) near[0].first or near[1].first else near[0].first
    }
}
