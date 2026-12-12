package com.amak.phonebridge

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapShader
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.RadialGradient
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.Typeface
import android.os.SystemClock
import android.view.MotionEvent
import android.view.View
import java.util.Calendar
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sin
import kotlin.math.sqrt

/** The player's looks, as on the laptop: which one, and their colour and edge glow (kept on the phone). */
object LyricLooks {
    val ALL = listOf("list", "stage", "glow", "orbit", "dots", "clock")
    fun name(k: String) = when (k) {
        "stage" -> "Stage: a word at a time"
        "glow" -> "Glow: the cover, lit"
        "orbit" -> "Orbit: the cover in a burst"
        "dots" -> "Dots: an LED panel"
        "clock" -> "Clock: a big clock"
        else -> "List: every line"
    }

    private fun prefs(c: Context) = c.getSharedPreferences("ui", Context.MODE_PRIVATE)
    fun look(c: Context) = prefs(c).getString("lyricLook", "list")!!.takeIf { it in ALL } ?: "list"
    fun setLook(c: Context, k: String) = prefs(c).edit().putString("lyricLook", k).apply()
    /** The colour picked for "custom". */
    fun custom(c: Context) = prefs(c).getInt("lyricCustom", 0xFF5B8CFF.toInt())
    fun setCustom(c: Context, v: Int) = prefs(c).edit().putInt("lyricCustom", v or 0xFF000000.toInt()).apply()
    /** cover, red, white or custom. */
    fun colour(c: Context) = prefs(c).getString("lyricColour", "cover")!!
    fun setColour(c: Context, k: String) = prefs(c).edit().putString("lyricColour", k).apply()
    /** The edges' glow, 0 (off) to 100. */
    fun glow(c: Context) = prefs(c).getInt("lyricGlow", 30).coerceIn(0, 100)
    fun setGlow(c: Context, v: Int) = prefs(c).edit().putInt("lyricGlow", v.coerceIn(0, 100)).apply()

    const val RED = 0xFFEB2F37.toInt()

    /** The cover's most telling colour, bright enough to glow; null for a grey cover. */
    fun accentOf(b: Bitmap): Int? {
        val s = Bitmap.createScaledBitmap(b, 24, 24, true)
        var x = 0.0; var y = 0.0; var weights = 0.0; var sats = 0.0
        for (py in 0 until 24) for (px in 0 until 24) {
            val c = s.getPixel(px, py)
            val r = Color.red(c) / 255.0; val g = Color.green(c) / 255.0; val bl = Color.blue(c) / 255.0
            val mx = max(r, max(g, bl)); val mn = min(r, min(g, bl))
            if (mx < 0.16) continue
            val sat = (mx - mn) / mx
            if (sat < 0.12) continue
            var h = when (mx) { r -> (g - bl) / (mx - mn); g -> 2 + (bl - r) / (mx - mn); else -> 4 + (r - g) / (mx - mn) }
            h *= PI / 3
            val w = sat * sat * mx
            x += cos(h) * w; y += sin(h) * w; weights += w; sats += sat * w
        }
        if (s !== b) s.recycle()
        if (weights < 24 * 24 * 0.012 || hypot(x, y) < weights * 0.25) return null
        var hue = Math.toDegrees(atan2(y, x)).toFloat()
        if (hue < 0) hue += 360f
        return Color.HSVToColor(floatArrayOf(hue, (sats / weights * 1.1).coerceIn(0.5, 0.9).toFloat(), 0.98f))
    }

    /** A line's words with when each is sung (the words spread over the line when only the line is timed). */
    fun words(l: SongLyrics.Line): List<Pair<String, Int>> {
        if (l.words.isNotEmpty()) {
            val out = ArrayList<Pair<String, Int>>()
            var i = 0
            for ((at, len) in l.words) {
                val t = l.text.substring(i.coerceAtMost(l.text.length), (i + len).coerceAtMost(l.text.length)).trim()
                i += len
                if (t.isNotEmpty()) out += t to at
            }
            if (out.isNotEmpty()) return out
        }
        val parts = l.text.split(' ').filter { it.isNotBlank() }
        val span = (l.end - l.start).coerceIn(600, 9000) * 0.72
        return parts.mapIndexed { k, w -> w to (l.start + span * k / max(1, parts.size)).toInt() }
    }

    /** The line to show at [now]: the one being sung, or -1 in a long gap (or before the first). */
    fun showing(l: SongLyrics, now: Long): Int {
        val at = l.at(now)
        if (at < 0) return -1
        val line = l.lines[at]
        val soon = at + 1 < l.lines.size && l.lines[at + 1].start - now < 2200
        return if (now < line.end + 900 || soon) at else -1
    }
}

/**
 * The player's middle, drawn in the chosen look. It fits whatever room it has: everything is sized
 * from the view's own width and height, so it reads on a phone held either way.
 */
class LyricStage(c: Context) : View(c) {
    var look = "stage"
        set(v) { field = v; reset(); invalidate() }
    var lyrics: SongLyrics? = null
        set(v) { field = v; reset(); invalidate() }
    var cover: Bitmap? = null
        set(v) { field = v; coverShader = null; invalidate() }
    var accent = LyricLooks.RED
        set(v) { field = v; invalidate() }
    /** 0 to 1. */
    var glow = 0.3f
        set(v) { field = v; invalidate() }
    var title = ""
    var artist = ""
    /** Where the song is, in ms (below zero: unknown), and whether it plays. */
    var now: () -> Long = { -1 }
    var playing: () -> Boolean = { false }
    var length: () -> Long = { 0 }
    var onSeek: ((Long) -> Unit)? = null
    /** Where the words may go (the space the player's own top and controls leave); the edges light the whole view. */
    var area: RectF? = null
        set(v) { field = v; dotsLine = -2; invalidate() }

    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val bold = Typeface.create("sans-serif", Typeface.BOLD)
    private val black = Typeface.create("sans-serif-black", Typeface.NORMAL)
    private val hits = ArrayList<Pair<RectF, Int>>()
    private var clock = 0.0
    private var last = 0L
    private var coverShader: BitmapShader? = null

    // Stage: every word of the song in one row of time
    private var all: List<Pair<String, Int>> = emptyList()
    private var at = -1.5
    private var quiet = 1.0
    // Orbit / River: the beat, made from the words when there's no sound to hear
    private var pulse = 0.0
    private var lastWord = -1
    private var said = -2
    private var angle = 0f

    // Dots: the current line's lit cells
    private var dotsLine = -2
    private var dotsWords: List<Triple<Int, List<Pair<Int, Int>>, IntArray>> = emptyList()
    private var dotsSize = 0

    private fun reset() {
        all = lyrics?.takeIf { it.timed }?.lines?.flatMap { LyricLooks.words(it) } ?: emptyList()
        at = -1.5; quiet = 1.0; dotsLine = -2
    }

    private val moves get() = motionOn()

    override fun onDraw(c: Canvas) {
        val t = SystemClock.uptimeMillis()
        val dt = if (last == 0L) 0.016 else ((t - last) / 1000.0).coerceIn(0.0, 0.1)
        last = t
        clock += dt
        hits.clear()
        val box = area ?: RectF(0f, 0f, width.toFloat(), height.toFloat())
        val w = box.width(); val h = box.height()
        if (w < 20 || h < 20) return
        val ms = now()
        val l = lyrics
        c.save()
        c.translate(box.left, box.top)
        // a clean paint for each frame: nothing (a see-through colour, a gradient) carries over from the last one
        p.reset(); p.isAntiAlias = true
        when (look) {
            "stage" -> stage(c, w, h, ms, dt)
            "glow" -> glowLook(c, w, h, ms)
            "orbit" -> orbit(c, w, h, ms, dt)
            "dots" -> dots(c, w, h, ms)
            "clock" -> clockLook(c, w, h, ms)
        }
        c.restore()
        edges(c, width.toFloat(), height.toFloat())
        // keep moving while the song plays (or something is still settling)
        if (l != null && (playing() || quiet in 0.02..0.98 || clock < 1.5)) postInvalidateOnAnimation()
        else if (look == "clock") postInvalidateDelayed(1000) // the time goes on while the music doesn't
        // what's on screen, for screen readers
        val i = line(ms)
        if (i != said) { said = i; contentDescription = l?.lines?.getOrNull(i)?.text ?: "Lyrics" }
    }

    // ------------------------------------------------------------ shared

    private fun line(ms: Long): Int {
        val l = lyrics ?: return -1
        if (!l.timed || ms < 0) return -1
        val at = LyricLooks.showing(l, ms)
        return if (at >= 0) at else if (l.at(ms) + 1 < l.lines.size) l.at(ms) + 1 else -1
    }

    private fun edges(c: Canvas, w: Float, h: Float) {
        val k = glow * (if (moves && playing()) 0.78f + 0.22f * (0.5f + 0.5f * sin(clock * 1.7).toFloat()) else 0.9f)
        if (k < 0.01f) return
        val band = (min(w, h) * 0.09f).coerceIn(20 * d, 70 * d) * (0.45f + 0.8f * k)
        val on = Color.argb((210 * k).toInt(), Color.red(accent), Color.green(accent), Color.blue(accent))
        val off = on and 0x00FFFFFF
        p.style = Paint.Style.FILL
        p.shader = LinearGradient(0f, 0f, 0f, band, on, off, Shader.TileMode.CLAMP); c.drawRect(0f, 0f, w, band, p)
        p.shader = LinearGradient(0f, h, 0f, h - band, on, off, Shader.TileMode.CLAMP); c.drawRect(0f, h - band, w, h, p)
        p.shader = LinearGradient(0f, 0f, band, 0f, on, off, Shader.TileMode.CLAMP); c.drawRect(0f, 0f, band, h, p)
        p.shader = LinearGradient(w, 0f, w - band, 0f, on, off, Shader.TileMode.CLAMP); c.drawRect(w - band, 0f, w, h, p)
        p.shader = null
    }

    /** Draws words in centred rows inside [box], each lit once sung; returns the rows' bottom. */
    private fun wordsIn(c: Canvas, words: List<Pair<String, Int>>, box: RectF, size0: Float, ms: Long, face: Typeface, caps: Boolean = false, dim: Int = 0x5C): Float {
        var size = size0
        p.typeface = face
        var rows: List<List<Pair<Pair<String, Int>, Float>>>
        while (true) {
            p.textSize = size
            val space = size * 0.3f
            val out = ArrayList<ArrayList<Pair<Pair<String, Int>, Float>>>()
            var row = ArrayList<Pair<Pair<String, Int>, Float>>()
            var x = 0f
            for (wd in words) {
                val text = if (caps) wd.first.uppercase() else wd.first
                val ww = p.measureText(text)
                if (row.isNotEmpty() && x + space + ww > box.width()) { out += row; row = ArrayList(); x = 0f }
                row += (text to wd.second) to ww
                x += (if (row.size > 1) space else 0f) + ww
            }
            if (row.isNotEmpty()) out += row
            rows = out
            val total = out.size * size * 1.25f
            if ((total > box.height() || out.any { r -> r.sumOf { it.second.toDouble() } + (r.size - 1) * space > box.width() }) && size > 12 * d) { size *= 0.9f; continue }
            break
        }
        val lineH = size * 1.25f
        var y = box.centerY() - rows.size * lineH / 2 + size
        for (r in rows) {
            val space = size * 0.3f
            val rw = r.sumOf { it.second.toDouble() }.toFloat() + (r.size - 1) * space
            var x = box.centerX() - rw / 2
            for ((wd, ww) in r) {
                p.color = if (ms >= wd.second) Color.WHITE else Color.argb(dim, 255, 255, 255)
                c.drawText(wd.first, x, y, p)
                hits += RectF(x - 6 * d, y - size, x + ww + 6 * d, y + size * 0.3f) to wd.second
                x += ww + space
            }
            y += lineH
        }
        return y - lineH + size * 0.3f
    }

    private fun drawCover(c: Canvas, cx: Float, cy: Float, r: Float, round: Float, spin: Float = 0f) {
        p.color = Color.WHITE // fully opaque, whatever was drawn before
        val b = cover
        if (b == null) {
            p.color = 0xFF191919.toInt()
            if (round < 0) c.drawCircle(cx, cy, r, p) else c.drawRoundRect(cx - r, cy - r, cx + r, cy + r, round, round, p)
            return
        }
        val sh = coverShader ?: BitmapShader(b, Shader.TileMode.CLAMP, Shader.TileMode.CLAMP).also { coverShader = it }
        val m = Matrix()
        val k = 2 * r / min(b.width, b.height)
        m.setScale(k, k)
        m.postTranslate(cx - b.width * k / 2, cy - b.height * k / 2)
        if (spin != 0f) m.postRotate(spin, cx, cy)
        sh.setLocalMatrix(m)
        p.shader = sh
        if (round < 0) c.drawCircle(cx, cy, r, p) else c.drawRoundRect(cx - r, cy - r, cx + r, cy + r, round, round, p)
        p.shader = null
    }

    /** The beat when there's no sound to hear: a kick on each sung word. */
    private fun kick(ms: Long, dt: Double) {
        val l = lyrics
        if (l != null && l.timed && ms >= 0) {
            val i = l.at(ms)
            if (i >= 0) {
                var lastStart = -1
                for ((_, s) in LyricLooks.words(l.lines[i])) if (s <= ms) lastStart = s
                if (lastStart >= 0 && lastStart != lastWord) { lastWord = lastStart; if (ms - lastStart < 300) pulse = 1.0 }
            }
        }
        pulse *= exp(-dt * 5)
    }

    // ------------------------------------------------------------ Stage

    private fun stage(c: Canvas, w: Float, h: Float, ms: Long, dt: Double) {
        if (all.isEmpty() || ms < 0) return
        var lo = 0; var hi = all.size
        while (lo < hi) { val mid = (lo + hi) / 2; if (all[mid].second <= ms) lo = mid + 1 else hi = mid }
        val k = lo - 1
        val gap = lyrics?.let { LyricLooks.showing(it, ms) < 0 } ?: true
        val want = if (gap && k + 1 < all.size) k + 0.5 else k.toDouble()
        at = if (moves && abs(want - at) < 6) at + (want - at) * (1 - exp(-dt * 11)) else want
        quiet += ((if (gap) 1.0 else 0.0) - quiet) * (if (moves) 1 - exp(-dt * 6) else 1.0)
        val big = min(h * 0.2f, w * 0.26f)
        val midY = h * 0.5f
        val show = (1 - quiet * 0.85).toFloat()
        p.typeface = bold
        for (i in max(0, at.toInt() - 2)..min(all.size - 1, at.toInt() + 3)) {
            val dd = i - at
            // where it sits: -1 above, 0 in the middle, +1 below on its tag
            val (y, s, a) = when {
                dd <= -1 -> { val t = min(1.0, -dd - 1); Triple(lerp(-0.86, -1.3, t), lerp(0.36, 0.3, t), lerp(0.82, 0.0, t)) }
                dd <= 0 -> { val t = dd + 1; Triple(lerp(-0.86, 0.0, t), lerp(0.36, 1.0, t), lerp(0.82, 1.0, t)) }
                dd <= 1 -> Triple(lerp(0.0, 0.8, dd), lerp(1.0, 0.34, dd), 1.0)
                else -> { val t = min(1.0, dd - 1); Triple(lerp(0.8, 1.2, t), lerp(0.34, 0.3, t), lerp(1.0, 0.0, t)) }
            }
            val alpha = (a * show).toFloat()
            if (alpha < 0.02f) continue
            p.textSize = big * s.toFloat()
            val text = all[i].first
            var tw = p.measureText(text)
            if (tw > w * 0.86f) { p.textSize *= w * 0.86f / tw; tw = w * 0.86f }
            val cy = midY + (y * big).toFloat() + p.textSize * 0.35f
            val x = w / 2 - tw / 2
            val tag = (1 - abs(dd - 1) * 2.2).coerceIn(0.0, 1.0).toFloat()
            val centre = max(0.0, 1 - abs(dd)).toFloat()
            hits += RectF(x - 8 * d, cy - p.textSize, x + tw + 8 * d, cy + p.textSize * 0.3f) to all[i].second
            if (tag > 0.02f) {
                c.save(); c.rotate(-2.5f, w / 2, cy - p.textSize * 0.35f)
                p.color = accent; p.alpha = (255 * alpha * tag).toInt()
                c.drawRoundRect(x - p.textSize * 0.25f, cy - p.textSize * 0.95f, x + tw + p.textSize * 0.25f, cy + p.textSize * 0.25f, p.textSize * 0.18f, p.textSize * 0.18f, p)
                p.color = 0xFF120E08.toInt(); p.alpha = (255 * alpha * tag).toInt()
                c.drawText(text, x, cy, p)
                c.restore()
                if (tag > 0.98f) continue
            }
            if (centre > 0.02f) for (n in 4 downTo 1) {
                p.color = accent; p.alpha = (255 * alpha * (1 - tag) * centre * (0.5f - 0.09f * n)).toInt()
                c.drawText(text, x, cy + big * 0.016f * n * centre, p)
            }
            p.shader = LinearGradient(0f, cy - p.textSize, 0f, cy, Color.WHITE, mix(accent, Color.WHITE, 0.35f + 0.65f * (1 - centre)), Shader.TileMode.CLAMP)
            p.alpha = (255 * alpha * (1 - tag)).toInt()
            c.drawText(text, x, cy, p)
            p.shader = null
        }
        if (quiet > 0.05 && playing()) breathing(c, w / 2, midY, big)
    }

    private fun breathing(c: Canvas, cx: Float, cy: Float, big: Float) {
        val r = (big * 0.06f).coerceIn(3 * d, 7 * d)
        for (i in 0..2) {
            p.color = if (i == 1) accent else Color.WHITE
            p.alpha = (255 * quiet * (if (moves) 0.25 + 0.55 * (0.5 + 0.5 * sin(clock * 3 - i * 0.8)) else 0.5)).toInt()
            c.drawCircle(cx + (i - 1) * r * 3.4f, cy, r, p)
        }
    }

    // ------------------------------------------------------------ Glow

    private fun glowLook(c: Canvas, w: Float, h: Float, ms: Long) {
        val side = min(w * 0.62f, h * 0.42f)
        val cx = w / 2; val cy = h * 0.06f + side / 2
        // the cover's light, then the cover
        p.shader = RadialGradient(cx, cy, side * 0.95f, intArrayOf(Color.argb(150, Color.red(accent), Color.green(accent), Color.blue(accent)), 0), null, Shader.TileMode.CLAMP)
        c.drawCircle(cx, cy, side * 0.95f, p)
        p.shader = null
        drawCover(c, cx, cy, side / 2, 18 * d)
        val i = line(ms)
        val l = lyrics ?: return
        if (i < 0) return
        val bottom = wordsIn(c, LyricLooks.words(l.lines[i]), RectF(w * 0.06f, cy + side / 2 + 16 * d, w * 0.94f, cy + side / 2 + 16 * d + h * 0.26f), min(w * 0.075f, 30 * d), ms, bold)
        if (i + 1 < l.lines.size) {
            p.typeface = Typeface.DEFAULT; p.textSize = min(w * 0.045f, 17 * d); p.color = 0x73FFFFFF
            val t = l.lines[i + 1].text
            val tw = p.measureText(t).coerceAtMost(w * 0.9f)
            c.drawText(t, 0, t.length, (w - tw) / 2, bottom + 26 * d, p)
            hits += RectF(0f, bottom + 6 * d, w, bottom + 34 * d) to l.lines[i + 1].start
        }
    }

    // ------------------------------------------------------------ Orbit

    private fun orbit(c: Canvas, w: Float, h: Float, ms: Long, dt: Double) {
        kick(ms, dt)
        val wide = w > h
        val r = if (wide) min(h * 0.26f, w * 0.15f) else min(w * 0.26f, h * 0.17f)
        val cx = if (wide) w * 0.7f else w / 2
        val cy = if (wide) h / 2 else h * 0.3f
        if (moves && playing()) angle = (angle + (dt * 360 / 24).toFloat()) % 360
        val level = if (playing()) 0.15 + 0.5 * pulse else 0.05
        p.shader = RadialGradient(cx, cy, r * 2.05f, intArrayOf(Color.argb((90 + 120 * level).toInt(), 255, 255, 255), Color.argb((30 + 60 * level).toInt(), Color.red(accent), Color.green(accent), Color.blue(accent)), 0), floatArrayOf(0.5f, 0.68f, 1f), Shader.TileMode.CLAMP)
        c.drawCircle(cx, cy, r * 2.05f, p)
        p.shader = null
        p.strokeCap = Paint.Cap.ROUND
        p.strokeWidth = max(1.2f * d, r * 0.012f)
        val n = 160
        for (i in 0 until n) {
            val a = PI / 2 + i * 2 * PI / n
            val half = if (i < n / 2) i else n - 1 - i
            val wave = 0.5 + 0.5 * sin(clock * 1.1 + half * 0.31) * cos(clock * 0.63 - half * 0.17)
            val jag = 0.45 + 0.55 * abs((sin(i * 12.9898) * 43758.5453) % 1)
            val len = r * (0.04 + (if (playing()) 0.1 + 0.25 * wave * wave + pulse * (0.3 + 0.4 * wave) else 0.04) * 0.75) * jag
            p.color = Color.argb((90 + 150 * min(1.0, len / r * 2)).toInt(), 255, 255, 255)
            val dx = cos(a).toFloat(); val dy = sin(a).toFloat()
            c.drawLine(cx + dx * r * 0.98f, cy + dy * r * 0.98f, cx + dx * (r * 0.98f + len.toFloat()), cy + dy * (r * 0.98f + len.toFloat()), p)
        }
        drawCover(c, cx, cy, r, -1f, angle)
        p.style = Paint.Style.STROKE; p.strokeWidth = 1.5f * d; p.color = 0x8CFFFFFF.toInt()
        c.drawCircle(cx, cy, r, p)
        p.style = Paint.Style.FILL
        val i = line(ms)
        val l = lyrics ?: return
        if (i < 0) return
        val box = if (wide) RectF(w * 0.05f, h * 0.15f, cx - r * 1.9f, h * 0.85f) else RectF(w * 0.07f, cy + r * 1.9f, w * 0.93f, h * 0.97f)
        wordsIn(c, LyricLooks.words(l.lines[i]), box, min(box.width() * 0.09f, 30 * d), ms, bold, caps = true)
    }

    // ------------------------------------------------------------ Dots

    private fun dots(c: Canvas, w: Float, h: Float, ms: Long) {
        val i = line(ms)
        val l = lyrics
        if (i != dotsLine || dotsSize != w.toInt() * 10000 + h.toInt()) {
            dotsLine = i; dotsSize = w.toInt() * 10000 + h.toInt()
            dotsWords = if (l != null && i >= 0) layDots(LyricLooks.words(l.lines[i]), w, h) else emptyList()
        }
        val cell = dotsCell
        // the panel: every dot, faintly
        p.color = 0x1FFFFFFF
        val cols = (w / cell).toInt(); val rows = (h / cell).toInt()
        val ox = (w - cols * cell) / 2; val oy = (h - rows * cell) / 2
        for (y in 0 until rows) for (x in 0 until cols) c.drawCircle(ox + x * cell + cell / 2, oy + y * cell + cell / 2, cell * 0.2f, p)
        var current = -1
        for ((k, wd) in dotsWords.withIndex()) if (wd.first <= ms) current = k
        for ((k, wd) in dotsWords.withIndex()) {
            val (start, cells, box) = wd
            val age = ms - start
            val lit = if (age < 0) 0f else if (moves) min(1f, age / 260f) else 1f
            val hot = k == current && age < 900
            for ((x, y) in cells) {
                val on = lit >= 1f || (lit > 0f && x / box[2].toFloat() < lit)
                p.color = if (!on) 0x4DFFFFFF else if (hot) accent else 0xFFF2F2F2.toInt()
                c.drawCircle(ox + (box[0] + x) * cell + cell / 2, oy + (box[1] + y) * cell + cell / 2, cell * 0.4f, p)
            }
            hits += RectF(ox + box[0] * cell, oy + box[1] * cell, ox + (box[0] + box[2]) * cell, oy + (box[1] + box[3]) * cell) to start
        }
    }

    private var dotsCell = 8f

    /**
     * Each word as lit cells on the panel, in centred rows. Latin letters and digits use the app's
     * own 5x7 dot letters (crisp, and readable even small); anything else is drawn small and read back.
     */
    private fun layDots(words: List<Pair<String, Int>>, w: Float, h: Float): List<Triple<Int, List<Pair<Int, Int>>, IntArray>> {
        val shapes = words.map { (t, s) -> s to cellsOf(t.uppercase()) }
        // the biggest dots that fit: fewest rows of words, each no wider than the panel
        var cell = min(w / 30f, h / 12f)
        while (true) {
            val cols = (w / cell).toInt(); val rows = (h / cell).toInt()
            val maxW = cols - 2
            val gap = 4; val lineH = 10
            val placed = ArrayList<Triple<Int, List<Pair<Int, Int>>, IntArray>>()
            var x = 0; var y = 0; var used = 1
            val starts = arrayListOf(0)
            for ((k, sh) in shapes.withIndex()) {
                val (s, g) = sh
                if (x > 0 && x + gap + g.second > maxW) { x = 0; y += lineH; used++; starts += k }
                val gx = x + if (x > 0) gap else 0
                placed += Triple(s, g.first, intArrayOf(gx, y, g.second, 7))
                x = gx + g.second
            }
            val fits = placed.all { it.third[0] + it.third[2] <= maxW } && (used - 1) * lineH + 7 <= rows - 2
            if (!fits && cell > 3 * d) { cell *= 0.92f; continue }
            dotsCell = cell
            val top = (rows - ((used - 1) * lineH + 7)) / 2
            starts += placed.size
            for (r in 0 until starts.size - 1) {
                val a = starts[r]; val b = starts[r + 1]
                if (b <= a) continue
                val rowW = placed[b - 1].third[0] + placed[b - 1].third[2]
                val left = (cols - rowW) / 2
                for (k in a until b) { placed[k].third[0] += left; placed[k].third[1] += top }
            }
            return placed
        }
    }

    /** A word's lit cells and its width, in cells (7 tall). */
    private fun cellsOf(t: String): Pair<List<Pair<Int, Int>>, Int> {
        if (t.all { DotTextView.GLYPHS.containsKey(it) }) {
            val cells = ArrayList<Pair<Int, Int>>()
            var x = 0
            for (ch in t) {
                val rows = DotTextView.GLYPHS.getValue(ch)
                for ((ry, row) in rows.withIndex()) for ((rx, v) in row.withIndex()) if (v == '1') cells += (x + rx) to ry
                x += rows[0].length + 1
            }
            return cells to max(1, x - 1)
        }
        // not Latin: the letters drawn 7 dots tall and read back
        val tp = Paint(Paint.ANTI_ALIAS_FLAG).apply { typeface = black; color = Color.WHITE; textSize = 9f }
        val gw = max(1, tp.measureText(t).toInt() + 1)
        val b = Bitmap.createBitmap(gw, 9, Bitmap.Config.ALPHA_8)
        Canvas(b).drawText(t, 0f, 7.5f, tp)
        val cells = ArrayList<Pair<Int, Int>>()
        for (y in 0 until 7) for (x in 0 until gw) if (Color.alpha(b.getPixel(x, y + 1)) > 110) cells += x to y
        b.recycle()
        return cells to gw
    }

    // ------------------------------------------------------------ Clock

    private val digits = mapOf(
        '0' to "01110 10001 10011 10101 11001 10001 01110", '1' to "00100 01100 00100 00100 00100 00100 01110",
        '2' to "01110 10001 00001 00010 00100 01000 11111", '3' to "11110 00001 00001 01110 00001 00001 11110",
        '4' to "00010 00110 01010 10010 11111 00010 00010", '5' to "11111 10000 11110 00001 00001 10001 01110",
        '6' to "00110 01000 10000 11110 10001 10001 01110", '7' to "11111 00001 00010 00100 01000 01000 01000",
        '8' to "01110 10001 10001 01110 10001 10001 01110", '9' to "01110 10001 10001 01111 00001 00010 01100",
        ':' to "00000 00100 00100 00000 00100 00100 00000")

    private fun clockLook(c: Canvas, w: Float, h: Float, ms: Long) {
        val cal = Calendar.getInstance()
        val h24 = android.text.format.DateFormat.is24HourFormat(context)
        val hr = cal.get(if (h24) Calendar.HOUR_OF_DAY else Calendar.HOUR).let { if (!h24 && it == 0) 12 else it }
        val text = (if (h24) "%02d" else "%d").format(java.util.Locale.ROOT, hr) + ":" + "%02d".format(java.util.Locale.ROOT, cal.get(Calendar.MINUTE))
        val cell = min(w / (text.length * 6f + 2), h * 0.28f / 7)
        var x = (w - (text.length * 6 - 1) * cell) / 2
        val y0 = h * 0.2f
        for (ch in text) {
            val rowsOf = digits[ch]?.split(' ') ?: continue
            for ((ry, row) in rowsOf.withIndex()) for ((rx, v) in row.withIndex()) {
                p.color = if (v == '1') 0xFFF2F2F2.toInt() else 0x14FFFFFF
                c.drawCircle(x + rx * cell + cell / 2, y0 + ry * cell + cell / 2, cell * 0.36f, p)
            }
            x += 6 * cell
        }
        val under = y0 + 7 * cell
        p.typeface = Typeface.DEFAULT; p.textSize = min(w * 0.04f, 15 * d); p.color = 0x99FFFFFF.toInt()
        val song = if (artist.isNotEmpty()) "$title  ·  $artist" else title
        val sw = p.measureText(song).coerceAtMost(w * 0.9f)
        c.drawText(song, 0, song.length, (w - sw) / 2, under + 30 * d, p)
        val i = line(ms)
        val l = lyrics ?: return
        if (i >= 0) wordsIn(c, LyricLooks.words(l.lines[i]), RectF(w * 0.06f, under + 46 * d, w * 0.94f, h * 0.92f), min(w * 0.065f, 26 * d), ms, bold)
        p.color = accent; p.alpha = (255 * (if (moves && playing()) 0.4 + 0.6 * (0.5 + 0.5 * sin(clock * 2.4)) else 0.8)).toInt()
        c.drawCircle(w / 2, h * 0.95f, 3.5f * d, p)
    }

    // ------------------------------------------------------------ taps

    private var downX = 0f
    private var downY = 0f
    private var downAt = 0L
    /** Taps on the words do nothing while something is open over them, and for a moment after it closes. */
    var blocked = false
        set(v) { field = v; if (!v) quietUntil = SystemClock.uptimeMillis() + 450 }
    private var quietUntil = 0L
    private var downOnWord = false

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        // the words were drawn inside [area]: look for them there
        val ox = area?.left ?: 0f; val oy = area?.top ?: 0f
        val x = e.x - ox; val y = e.y - oy
        if (blocked || SystemClock.uptimeMillis() < quietUntil) { downOnWord = false; return false }
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                downX = e.x; downY = e.y; downAt = e.eventTime
                downOnWord = hits.any { it.first.contains(x, y) }
                return downOnWord
            }
            MotionEvent.ACTION_UP -> {
                // only a real tap that began on a word: not a drag, not a long press, not the end of a touch meant for something else
                if (!downOnWord || hypot(e.x - downX, e.y - downY) > 16 * d || e.eventTime - downAt > 600) return false
                downOnWord = false
                val hit = hits.firstOrNull { it.first.contains(x, y) } ?: return false
                onSeek?.invoke(hit.second.toLong())
                performClick()
                return true
            }
        }
        return true
    }

    override fun performClick(): Boolean { super.performClick(); return true }

    private fun lerp(a: Double, b: Double, t: Double) = a + (b - a) * t
    private fun mix(a: Int, b: Int, t: Float) = Color.rgb(
        (Color.red(a) + (Color.red(b) - Color.red(a)) * t).toInt(), (Color.green(a) + (Color.green(b) - Color.green(a)) * t).toInt(), (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * t).toInt())
}

/** A strip of every colour: tap or drag along it to pick one. */
class HueBar(c: Context) : View(c) {
    var onPick: ((Int) -> Unit)? = null
    private var hue = 220f
    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)

    fun show(color: Int) {
        val hsv = FloatArray(3)
        Color.colorToHSV(color, hsv)
        if (hsv[1] > 0.05f) { hue = hsv[0]; invalidate() }
    }

    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), (36 * d).toInt())

    override fun onDraw(c: Canvas) {
        val h = height.toFloat(); val w = width.toFloat()
        val colors = IntArray(13) { Color.HSVToColor(floatArrayOf(it * 30f % 360, 0.78f, 1f)) }
        p.shader = LinearGradient(0f, 0f, w, 0f, colors, null, Shader.TileMode.CLAMP)
        c.drawRoundRect(0f, h * 0.3f, w, h * 0.7f, h * 0.2f, h * 0.2f, p)
        p.shader = null
        val x = (hue / 360f * w).coerceIn(h / 2, w - h / 2)
        p.color = Color.HSVToColor(floatArrayOf(hue, 0.78f, 1f))
        c.drawCircle(x, h / 2, h / 2 - 3 * d, p)
        p.style = Paint.Style.STROKE; p.strokeWidth = 3 * d; p.color = Color.WHITE
        c.drawCircle(x, h / 2, h / 2 - 3 * d, p)
        p.style = Paint.Style.FILL
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        hue = (e.x / width).coerceIn(0f, 0.999f) * 360f
        invalidate()
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_MOVE -> parent.requestDisallowInterceptTouchEvent(true)
            MotionEvent.ACTION_UP -> onPick?.invoke(Color.HSVToColor(floatArrayOf(hue, 0.78f, 1f)))
        }
        return true
    }
}
