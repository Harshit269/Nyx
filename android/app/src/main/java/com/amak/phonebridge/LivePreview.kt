package com.amak.phonebridge

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.os.SystemClock
import android.view.View

/**
 * A live update as you've set it up: the chip at the top of a pretend screen and the card under
 * it, a file filling up dot by dot. It only moves while it's on screen.
 */
class LivePreview(c: Context) : View(c) {
    var accent = Live.COLOURS[0].second
        set(v) { field = v; invalidate() }
    var words = true
        set(v) { field = v; invalidate() }
    var dots = true
        set(v) { field = v; invalidate() }
    var screen = Color.BLACK
    var card = 0xFF1C1C1C.toInt()
    var ink = Color.WHITE
    var ink2 = 0xFF8C8C8C.toInt()
    var off = 0xFF2A2A2A.toInt()
    var chip = 0xFF2A2A2A.toInt()

    private val d = resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val r = RectF()
    private val icon = c.getDrawable(R.drawable.ic_stat_nyx)?.mutate()
    private val born = SystemClock.uptimeMillis()

    init {
        contentDescription = "Preview of a live update"
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_YES
    }

    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), (156 * d).toInt())

    override fun onDraw(cv: Canvas) {
        val w = width.toFloat()
        // the screen it sits on
        p.color = screen
        r.set(0f, 0f, w, height.toFloat())
        cv.drawRoundRect(r, 22 * d, 22 * d, p)

        // 0 to 1 over five seconds, a short rest at the full end
        val t = ((SystemClock.uptimeMillis() - born) % 5600L).coerceAtMost(5000L) / 5000f
        val pct = (t * 100).toInt()

        // the status bar: the time, then the chip
        p.typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
        p.textSize = 12 * d
        p.color = ink
        cv.drawText("9:41", 16 * d, 26 * d, p)
        val chipText = if (words) "$pct%" else ""
        p.textSize = 11.5f * d
        val tw = if (chipText.isEmpty()) 0f else p.measureText("100%")
        val left = 16 * d + p.measureText("9:41 ") + 8 * d
        r.set(left, 12 * d, left + 26 * d + (if (tw > 0) tw + 6 * d else 0f), 32 * d)
        // Android draws the chip in its own grey, whatever the colour: the colour is for the card
        p.color = chip
        cv.drawRoundRect(r, 10 * d, 10 * d, p)
        icon?.let {
            it.setTint(ink)
            val s = (13 * d).toInt()
            val x = (r.left + 7 * d).toInt(); val y = (r.centerY() - s / 2f).toInt()
            it.setBounds(x, y, x + s, y + s)
            it.draw(cv)
        }
        if (chipText.isNotEmpty()) {
            p.color = ink
            cv.drawText(chipText, r.left + 24 * d, r.centerY() + 4 * d, p)
        }

        // the card under it
        val top = 46 * d
        r.set(10 * d, top, w - 10 * d, height - 10 * d)
        p.color = card
        cv.drawRoundRect(r, 18 * d, 18 * d, p)
        icon?.let {
            it.setTint(accent)
            val s = (18 * d).toInt()
            it.setBounds((24 * d).toInt(), (top + 16 * d).toInt(), (24 * d).toInt() + s, (top + 16 * d).toInt() + s)
            it.draw(cv)
        }
        p.color = ink
        p.textSize = 14 * d
        cv.drawText("Sending Holiday photos.zip", 52 * d, top + 30 * d, p)
        p.color = ink2
        p.typeface = Typeface.create("sans-serif", Typeface.NORMAL)
        p.textSize = 12 * d
        val mb = 48 * t
        cv.drawText(String.format(java.util.Locale.ROOT, "To your laptop · %.1f MB of 48 MB", mb), 52 * d, top + 48 * d, p)

        // its progress, as Android draws it: thick where it's done, a hairline still to go, and
        // with dots, a mark every tenth along the done part
        val x0 = 24 * d; val x1 = w - 24 * d; val y = top + 76 * d
        val at = x0 + (x1 - x0) * t
        p.color = accent
        p.alpha = 110
        r.set(at + 3 * d, y - 1 * d, x1, y + 1 * d)
        cv.drawRoundRect(r, 1 * d, 1 * d, p)
        p.alpha = 255
        if (!dots) {
            r.set(x0, y - 3 * d, at, y + 3 * d)
            cv.drawRoundRect(r, 3 * d, 3 * d, p)
        } else {
            val marks = (1..9).map { x0 + (x1 - x0) * it / 10f }.filter { it < at - 4 * d }
            var from = x0
            for (m in marks) {
                r.set(from, y - 3 * d, m - 5 * d, y + 3 * d)
                if (r.width() > 0) cv.drawRoundRect(r, 3 * d, 3 * d, p)
                r.set(m - 4 * d, y - 4.5f * d, m + 4 * d, y + 4.5f * d)
                cv.drawRoundRect(r, 1.5f * d, 1.5f * d, p)
                from = m + 5 * d
            }
            r.set(from, y - 3 * d, at, y + 3 * d)
            if (r.width() > 0) cv.drawRoundRect(r, 3 * d, 3 * d, p)
        }
        if (isShown) postInvalidateDelayed(33) // about 30 a second is plenty for a preview
    }
}
