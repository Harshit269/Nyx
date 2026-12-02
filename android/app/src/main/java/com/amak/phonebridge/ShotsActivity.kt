package com.amak.phonebridge

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.Outline
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.format.DateUtils
import android.util.Base64
import android.view.GestureDetector
import android.view.Gravity
import android.view.MotionEvent
import android.view.ScaleGestureDetector
import android.view.View
import android.view.ViewGroup
import android.view.ViewOutlineProvider
import android.widget.BaseAdapter
import android.widget.FrameLayout
import android.widget.GridView
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONObject
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * The laptop's newest screenshots. Nothing is sent until this screen is open, and nothing is
 * kept on the phone unless you tap Save.
 */
class ShotsActivity : Activity() {
    companion object {
        private val main = Handler(Looper.getMainLooper())
        @Volatile private var current: ShotsActivity? = null

        /** {t:"shots"} and {t:"shot"} from the laptop (on the link's thread: decode here). */
        fun onMessage(o: JSONObject) {
            if (current == null) return // no screen open: nothing was asked for
            if (o.optString("t") == "shot") {
                val b = decode(o.optString("data"), 3_000_000)
                main.post { current?.opened(o.optString("id"), b) }
                return
            }
            val items = ArrayList<Shot>()
            o.optJSONArray("items")?.let { a ->
                for (i in 0 until min(a.length(), 60)) {
                    val s = a.optJSONObject(i) ?: continue
                    val b = decode(s.optString("thumb"), 300_000) ?: continue
                    items.add(Shot(s.optString("id").take(40), s.optString("name").take(200), s.optLong("time"), b))
                }
            }
            main.post { current?.listed(o.optBoolean("on"), o.optString("stamp"), items) }
        }

        private fun decode(b64: String, limit: Int): Bitmap? {
            if (b64.isEmpty() || b64.length > limit) return null
            return try {
                val b = Base64.decode(b64, Base64.DEFAULT)
                val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                BitmapFactory.decodeByteArray(b, 0, b.size, o)
                if (o.outWidth !in 1..4096 || o.outHeight !in 1..4096) return null
                BitmapFactory.decodeByteArray(b, 0, b.size)
            } catch (e: Exception) { null }
        }
    }

    private class Shot(val id: String, val name: String, val time: Long, val thumb: Bitmap)

    private val black = Color.BLACK
    private val tile = 0xFF141414.toInt()
    private val ink = Color.WHITE
    private val dim = 0xFF8A8A8A.toInt()

    private var shots: List<Shot> = emptyList()
    private var stamp = ""
    private var answered = false
    private var off = false
    private var resumedAt = 0L
    private var open: Shot? = null
    private lateinit var sub: TextView
    private lateinit var empty: TextView
    private lateinit var viewer: LinearLayout
    private lateinit var image: ZoomView
    private lateinit var viewerNote: TextView
    private val adapter = Adapter()

    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()
    private fun linked() = LinkService.instance != null && LinkService.linkKind.isNotEmpty()
    private fun send(o: JSONObject) { if (linked()) LinkService.instance?.send(o) }

    /** Asks for the list; the laptop answers only when there's something new. */
    private val poll = object : Runnable {
        override fun run() {
            send(JSONObject().put("t", "get_shots").put("have", stamp))
            state()
            main.postDelayed(this, 4000)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.statusBarColor = black
        window.navigationBarColor = black

        val root = FrameLayout(this)
        root.setBackgroundColor(black)

        val page = LinearLayout(this)
        page.orientation = LinearLayout.VERTICAL
        page.setPadding(dp(16), dp(14), dp(16), 0)
        val top = LinearLayout(this)
        top.gravity = Gravity.CENTER_VERTICAL
        val names = LinearLayout(this)
        names.orientation = LinearLayout.VERTICAL
        names.addView(label("Laptop screenshots", 22f, ink, true))
        sub = label("", 13f, dim, false)
        names.addView(sub)
        top.addView(names, LinearLayout.LayoutParams(0, -2, 1f))
        top.addView(close { finish() })
        page.addView(top)

        val body = FrameLayout(this)
        val grid = GridView(this)
        grid.numColumns = if (resources.configuration.screenWidthDp >= 600) 4 else 2
        grid.horizontalSpacing = dp(10)
        grid.verticalSpacing = dp(14)
        grid.clipToPadding = false
        grid.setPadding(0, dp(16), 0, dp(24))
        grid.isVerticalScrollBarEnabled = false
        grid.adapter = adapter
        grid.setOnItemClickListener { _, _, i, _ -> shots.getOrNull(i)?.let { show(it) } }
        body.addView(grid, FrameLayout.LayoutParams(-1, -1))
        empty = label("", 15f, dim, false)
        empty.gravity = Gravity.CENTER
        empty.setPadding(dp(24), 0, dp(24), dp(60))
        body.addView(empty, FrameLayout.LayoutParams(-1, -1))
        page.addView(body, LinearLayout.LayoutParams(-1, 0, 1f))
        root.addView(page, FrameLayout.LayoutParams(-1, -1))

        // one picture, full screen
        viewer = LinearLayout(this)
        viewer.orientation = LinearLayout.VERTICAL
        viewer.setBackgroundColor(black)
        viewer.isClickable = true // nothing behind it gets the taps
        viewer.visibility = View.GONE
        val bar = LinearLayout(this)
        bar.gravity = Gravity.CENTER_VERTICAL
        bar.setPadding(dp(16), dp(14), dp(16), dp(8))
        viewerNote = label("", 13f, dim, false)
        viewerNote.maxLines = 2
        bar.addView(viewerNote, LinearLayout.LayoutParams(0, -2, 1f))
        bar.addView(close { hide() })
        viewer.addView(bar)
        image = ZoomView(this)
        viewer.addView(image, LinearLayout.LayoutParams(-1, 0, 1f))
        val save = label("Save to phone", 15f, black, true)
        save.gravity = Gravity.CENTER
        save.background = GradientDrawable().apply { setColor(ink); cornerRadius = dp(24).toFloat() }
        save.setOnClickListener {
            val s = open ?: return@setOnClickListener
            if (!linked()) { viewerNote.text = "Your laptop isn't linked."; return@setOnClickListener }
            send(JSONObject().put("t", "shot_save").put("id", s.id))
            viewerNote.text = "Saving the full picture to Downloads/Nyx…"
        }
        viewer.addView(save, LinearLayout.LayoutParams(-1, dp(48)).also { it.setMargins(dp(16), dp(12), dp(16), dp(16)) })
        root.addView(viewer, FrameLayout.LayoutParams(-1, -1))
        setContentView(root)
    }

    override fun onResume() {
        super.onResume()
        current = this
        resumedAt = System.currentTimeMillis()
        main.post(poll)
    }

    override fun onPause() {
        super.onPause()
        main.removeCallbacks(poll)
        if (current === this) current = null
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        @Suppress("DEPRECATION")
        if (open != null) hide() else super.onBackPressed()
    }

    private fun listed(on: Boolean, newStamp: String, items: List<Shot>) {
        answered = true
        off = !on
        shots = if (on) items else emptyList()
        stamp = if (on) newStamp else ""
        adapter.notifyDataSetChanged()
        state()
    }

    private fun state() {
        sub.text = when {
            !linked() -> "Laptop not linked"
            shots.isEmpty() -> ""
            else -> "${shots.size} newest"
        }
        empty.visibility = if (shots.isEmpty()) View.VISIBLE else View.GONE
        empty.text = when {
            !linked() -> "Your laptop isn't linked. Open Nyx and turn Bridge on."
            off -> "Switched off on the laptop: Nyx > Settings > Show this laptop's screenshots on your phone."
            answered -> "No screenshots yet. Press Win + Print Screen on the laptop and it shows here."
            System.currentTimeMillis() - resumedAt > 10_000 -> "The laptop didn't answer. Check that Nyx on the laptop is up to date."
            else -> "Getting them from your laptop…"
        }
    }

    private fun show(s: Shot) {
        open = s
        image.set(s.thumb, fresh = true) // small until the sharp one arrives
        viewerNote.text = s.name
        viewer.visibility = View.VISIBLE
        if (linked()) send(JSONObject().put("t", "shot_view").put("id", s.id))
        else viewerNote.text = "Your laptop isn't linked, so this is only the small preview."
    }

    private fun opened(id: String, b: Bitmap?) {
        if (open?.id != id) return
        if (b != null) image.set(b, fresh = false)
        else viewerNote.text = "The laptop couldn't open this one. It may have been deleted there."
    }

    private fun hide() {
        open = null
        viewer.visibility = View.GONE
        image.setImageDrawable(null)
    }

    private fun label(s: String, size: Float, color: Int, bold: Boolean) = TextView(this).apply {
        text = s; textSize = size; setTextColor(color)
        if (bold) typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
    }

    private fun close(onClick: () -> Unit): View {
        val v = label("✕", 18f, ink, false)
        v.gravity = Gravity.CENTER
        v.contentDescription = "Close"
        v.setOnClickListener { onClick() }
        v.layoutParams = LinearLayout.LayoutParams(dp(48), dp(48))
        return v
    }

    private inner class Adapter : BaseAdapter() {
        override fun getCount() = shots.size
        override fun getItem(i: Int): Any = shots[i]
        override fun getItemId(i: Int) = i.toLong()
        override fun getView(i: Int, old: View?, parent: ViewGroup): View {
            val box = old as? LinearLayout ?: LinearLayout(this@ShotsActivity).apply {
                orientation = LinearLayout.VERTICAL
                addView(ImageView(context).apply {
                    scaleType = ImageView.ScaleType.CENTER_CROP
                    setBackgroundColor(tile)
                    outlineProvider = object : ViewOutlineProvider() {
                        override fun getOutline(v: View, o: Outline) = o.setRoundRect(0, 0, v.width, v.height, dp(16).toFloat())
                    }
                    clipToOutline = true
                }, LinearLayout.LayoutParams(-1, dp(112)))
                addView(label("", 12f, dim, false).apply { setPadding(dp(4), dp(6), 0, 0) })
            }
            val s = shots[i]
            (box.getChildAt(0) as ImageView).setImageBitmap(s.thumb)
            val ago = DateUtils.getRelativeTimeSpanString(s.time, System.currentTimeMillis(), DateUtils.MINUTE_IN_MILLIS)
            (box.getChildAt(1) as TextView).text = ago
            box.contentDescription = "Screenshot, $ago"
            return box
        }
    }

    /** Pinch or double-tap to zoom, drag to look around. */
    @SuppressLint("AppCompatCustomView")
    private class ZoomView(c: Context) : ImageView(c) {
        private var zoom = 1f
        private var panX = 0f
        private var panY = 0f
        private var bw = 0
        private var bh = 0
        private val scale = ScaleGestureDetector(c, object : ScaleGestureDetector.SimpleOnScaleGestureListener() {
            override fun onScale(d: ScaleGestureDetector): Boolean { zoomTo(zoom * d.scaleFactor, d.focusX, d.focusY); return true }
        })
        private val moves = GestureDetector(c, object : GestureDetector.SimpleOnGestureListener() {
            override fun onDown(e: MotionEvent) = true
            override fun onScroll(a: MotionEvent?, b: MotionEvent, dx: Float, dy: Float): Boolean { panX -= dx; panY -= dy; place(); return true }
            override fun onDoubleTap(e: MotionEvent): Boolean { zoomTo(if (zoom > 1.2f) 1f else 2.5f, e.x, e.y); return true }
        })

        init { scaleType = ScaleType.MATRIX }

        /** [fresh]: another picture, so start unzoomed; the sharp version of the same one keeps your zoom. */
        fun set(b: Bitmap, fresh: Boolean) {
            setImageBitmap(b)
            bw = b.width; bh = b.height
            if (fresh) { zoom = 1f; panX = 0f; panY = 0f }
            place()
        }

        private fun zoomTo(z: Float, fx: Float, fy: Float) {
            val n = z.coerceIn(1f, 8f)
            val k = n / zoom
            // the point under the fingers stays put (pan is measured from the middle)
            val cx = fx - width / 2f
            val cy = fy - height / 2f
            panX = cx - (cx - panX) * k
            panY = cy - (cy - panY) * k
            zoom = n
            place()
        }

        private fun place() {
            if (bw == 0 || width == 0) return
            val s = min(width.toFloat() / bw, height.toFloat() / bh) * zoom
            val mx = max(0f, (bw * s - width) / 2)
            val my = max(0f, (bh * s - height) / 2)
            panX = panX.coerceIn(-mx, mx)
            panY = panY.coerceIn(-my, my)
            imageMatrix = Matrix().apply { setScale(s, s); postTranslate((width - bw * s) / 2 + panX, (height - bh * s) / 2 + panY) }
        }

        override fun onSizeChanged(w: Int, h: Int, ow: Int, oh: Int) { super.onSizeChanged(w, h, ow, oh); place() }

        @SuppressLint("ClickableViewAccessibility")
        override fun onTouchEvent(e: MotionEvent): Boolean {
            scale.onTouchEvent(e)
            if (!scale.isInProgress) moves.onTouchEvent(e)
            return true
        }
    }
}
