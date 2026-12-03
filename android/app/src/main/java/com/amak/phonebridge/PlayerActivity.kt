package com.amak.phonebridge

import android.app.Activity
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Outline
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.Spannable
import android.text.SpannableString
import android.text.TextUtils
import android.text.style.ForegroundColorSpan
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewOutlineProvider
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import org.json.JSONObject
import kotlin.math.roundToInt

/** What plays on the laptop, over the whole screen: its cover, where it is, and the words as they're sung. */
class PlayerActivity : Activity() {
    companion object {
        private val main by lazy { Handler(Looper.getMainLooper()) }
        private var current: PlayerActivity? = null

        /** {t:"lyrics"} from the laptop. */
        fun onMessage(o: JSONObject) {
            val l = SongLyrics.parse(o)
            main.post { current?.got(o, l) }
        }
    }

    private val ink = Color.WHITE
    private val dim = 0x8CFFFFFF.toInt()
    private lateinit var back: ImageView
    private lateinit var art: ImageView
    private lateinit var title: TextView
    private lateinit var artist: TextView
    private lateinit var seek: DotSeek
    private lateinit var now: TextView
    private lateinit var total: TextView
    private lateinit var prev: ImageView
    private lateinit var play: ImageView
    private lateinit var next: ImageView
    private lateinit var scroll: ScrollView
    private lateinit var words: LinearLayout
    private lateinit var say: TextView

    private var song = ""
    private var artShown: Bitmap? = null
    private var lyrics: SongLyrics? = null
    private var line = -2
    private var sung = -1
    private var touchedAt = 0L
    private var dragging = false
    private var shown = false

    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()

    private val tick = object : Runnable {
        override fun run() {
            follow()
            // words need a smoother clock than a progress bar, and a paused song none at all
            val s = LaptopMedia.state
            main.postDelayed(this, if (s?.playing == true && lyrics?.timed == true) 60 else 400)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.statusBarColor = Color.BLACK
        window.navigationBarColor = Color.BLACK
        build()
    }

    override fun onConfigurationChanged(c: android.content.res.Configuration) {
        super.onConfigurationChanged(c)
        build()
        song = ""
        artShown = null
        if (shown) render()
    }

    /** On its side there is no height for lyrics under everything else: they get their own half. */
    private fun build() {
        val side = resources.configuration.screenHeightDp < 480
        val root = FrameLayout(this)
        root.setBackgroundColor(Color.BLACK)
        back = ImageView(this)
        back.scaleType = ImageView.ScaleType.CENTER_CROP
        back.alpha = 0.5f
        back.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        root.addView(back, FrameLayout.LayoutParams(-1, -1))
        val shade = View(this)
        shade.background = GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM, intArrayOf(0x66000000, 0xB3000000.toInt(), 0xF2000000.toInt()))
        root.addView(shade, FrameLayout.LayoutParams(-1, -1))

        val page = LinearLayout(this)
        page.orientation = LinearLayout.VERTICAL
        page.setPadding(dp(24), dp(16), dp(24), dp(20))
        page.fitsSystemWindows = true

        val head = LinearLayout(this)
        head.gravity = Gravity.CENTER_VERTICAL
        art = ImageView(this)
        art.scaleType = ImageView.ScaleType.CENTER_CROP
        art.background = GradientDrawable().also { it.setColor(0x22FFFFFF); it.cornerRadius = dp(16).toFloat() }
        art.outlineProvider = object : ViewOutlineProvider() {
            override fun getOutline(v: View, o: Outline) = o.setRoundRect(0, 0, v.width, v.height, dp(16).toFloat())
        }
        art.clipToOutline = true
        head.addView(art, LinearLayout.LayoutParams(dp(72), dp(72)))
        val names = LinearLayout(this)
        names.orientation = LinearLayout.VERTICAL
        title = label("", 20f, ink, true).also { it.maxLines = 2; it.ellipsize = TextUtils.TruncateAt.END }
        artist = label("", 14f, dim, false).also { it.maxLines = 1; it.ellipsize = TextUtils.TruncateAt.END }
        names.addView(title)
        names.addView(artist)
        head.addView(names, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(16) })
        val close = label("✕", 18f, ink, false)
        close.gravity = Gravity.CENTER
        close.contentDescription = "Close"
        close.background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), null, round(Color.WHITE, 24))
        close.setOnClickListener { finish() }
        head.addView(close, LinearLayout.LayoutParams(dp(48), dp(48)))
        val controls = if (!side) page else LinearLayout(this).also { it.orientation = LinearLayout.VERTICAL; page.orientation = LinearLayout.HORIZONTAL; page.addView(it, LinearLayout.LayoutParams(0, -1, 1f)) }
        controls.addView(head)
        if (side) controls.addView(View(this), LinearLayout.LayoutParams(1, 0, 1f))

        val middle = FrameLayout(this)
        words = LinearLayout(this)
        words.orientation = LinearLayout.VERTICAL
        scroll = ScrollView(this)
        scroll.isVerticalScrollBarEnabled = false
        scroll.isVerticalFadingEdgeEnabled = true
        scroll.setFadingEdgeLength(dp(if (side) 36 else 72))
        scroll.addView(words)
        scroll.setOnTouchListener { _, e ->
            if (e.actionMasked == MotionEvent.ACTION_MOVE) touchedAt = SystemClock.uptimeMillis()
            false
        }
        middle.addView(scroll, FrameLayout.LayoutParams(-1, -1))
        say = label("", 16f, dim, false)
        say.gravity = Gravity.CENTER
        middle.addView(say, FrameLayout.LayoutParams(-1, -1))
        if (side) page.addView(middle, LinearLayout.LayoutParams(0, -1, 1.2f).also { it.marginStart = dp(28) })
        else page.addView(middle, LinearLayout.LayoutParams(-1, 0, 1f).also { it.topMargin = dp(20); it.bottomMargin = dp(12) })

        seek = DotSeek(this)
        seek.contentDescription = "Position in the song"
        seek.onDrag = { dragging = it >= 0; if (it >= 0) now.text = clock(it) }
        seek.onSeek = { dragging = false; LaptopMedia.seek(it); touchedAt = 0; follow() }
        controls.addView(seek, LinearLayout.LayoutParams(-1, -2))
        val times = LinearLayout(this)
        now = label("", 12f, dim, false)
        total = label("", 12f, dim, false)
        times.addView(now, LinearLayout.LayoutParams(0, -2, 1f))
        times.addView(total)
        controls.addView(times)

        val btns = LinearLayout(this)
        btns.gravity = Gravity.CENTER
        prev = btn(R.drawable.ic_prev, "Previous", false) { LaptopMedia.command("prev") }
        play = btn(R.drawable.ic_play, "Play or pause", true) { LaptopMedia.command("play_pause") }
        next = btn(R.drawable.ic_next, "Next", false) { LaptopMedia.command("next") }
        btns.addView(prev, LinearLayout.LayoutParams(dp(60), dp(60)))
        btns.addView(play, LinearLayout.LayoutParams(dp(72), dp(72)).also { it.marginStart = dp(22); it.marginEnd = dp(22) })
        btns.addView(next, LinearLayout.LayoutParams(dp(60), dp(60)))
        controls.addView(btns, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(14) })
        root.addView(page, FrameLayout.LayoutParams(-1, -1))
        setContentView(root)
        // the words keep the screen awake only while they're moving
    }

    override fun onResume() {
        super.onResume()
        current = this
        shown = true
        LaptopMedia.onPlayer = { render() }
        render()
        main.post(tick)
    }

    override fun onPause() {
        super.onPause()
        shown = false
        main.removeCallbacks(tick)
        LaptopMedia.onPlayer = null
        if (current === this) current = null
    }

    private fun render() {
        val s = LaptopMedia.state
        if (s == null) { finish(); return }
        title.text = s.title
        artist.text = listOf(s.artist, s.app).filter { it.isNotEmpty() }.joinToString(" · ")
        if (artShown !== s.art || song.isEmpty()) {
            artShown = s.art
            if (s.art != null) {
                art.scaleType = ImageView.ScaleType.CENTER_CROP
                art.setImageBitmap(s.art)
                // tiny and stretched is a soft blur that costs nothing
                back.setImageBitmap(softBlur(s.art))
            } else {
                art.scaleType = ImageView.ScaleType.CENTER
                art.setImageResource(R.drawable.ic_music)
                back.setImageDrawable(null)
            }
        }
        play.setImageResource(if (s.playing) R.drawable.ic_pause else R.drawable.ic_play)
        for ((b, on) in listOf(prev to s.canPrev, next to s.canNext)) { b.isEnabled = on; b.alpha = if (on) 1f else 0.35f }
        seek.length = s.length
        seek.canSeek = s.canSeek
        seek.visibility = if (s.length > 0) View.VISIBLE else View.INVISIBLE
        total.text = if (s.length > 0) clock(s.length) else ""
        if (s.playing) window.addFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        else window.clearFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        val key = s.title + "\n" + s.artist
        if (key != song) { song = key; ask() }
        follow()
    }

    private fun ask() {
        lyrics = null
        words.removeAllViews()
        line = -2
        tell("Looking for the lyrics…")
        LinkService.instance?.send(JSONObject().put("t", "get_lyrics"))
        val asked = song
        main.postDelayed({ if (song == asked && lyrics == null && say.text == "Looking for the lyrics…") tell("The laptop didn't answer. It needs Nyx 1.9.") }, 30_000)
    }

    private fun tell(msg: String) { say.text = msg; say.visibility = if (msg.isEmpty()) View.GONE else View.VISIBLE }

    private fun got(o: JSONObject, l: SongLyrics?) {
        if (o.optString("title") + "\n" + o.optString("artist") != song) return // the last song's
        lyrics = l
        words.removeAllViews()
        line = -2
        tell(when {
            l != null -> ""
            o.optBoolean("instrumental") -> "Instrumental. Nothing to sing."
            o.optBoolean("error") -> "Couldn't reach the lyrics. Check the laptop's internet."
            else -> "No lyrics for this one."
        })
        if (l == null) return
        for (x in l.lines) {
            val t = label(x.text, if (l.timed) 24f else 17f, if (l.timed && (LaptopMedia.state?.length ?: 0) > 0) dim else ink, l.timed)
            t.setPadding(0, dp(if (l.timed) 9 else 4), 0, dp(if (l.timed) 9 else 4))
            if (l.timed) t.setOnClickListener { if (LaptopMedia.state?.canSeek == true) { touchedAt = 0; LaptopMedia.seek(x.start.toLong()); follow() } }
            words.addView(t, LinearLayout.LayoutParams(-1, -2))
        }
        words.setPadding(0, dp(if (l.timed) 40 else 8), 0, dp(if (l.timed) 240 else 24))
        scroll.scrollTo(0, 0)
        follow()
    }

    private fun follow() {
        val s = LaptopMedia.state ?: return
        val at = s.now()
        seek.pos = at
        if (!dragging) now.text = if (s.length > 0) clock(at) else ""
        val l = lyrics ?: return
        if (!l.timed || s.length <= 0) return
        val n = l.at(at)
        if (n != line) {
            (words.getChildAt(line) as? TextView)?.let { it.text = l.lines[line].text; it.setTextColor(dim) }
            line = n
            sung = -1
            val v = words.getChildAt(n)
            if (v != null && SystemClock.uptimeMillis() - touchedAt > 4000) {
                val to = v.top - scroll.height / 3
                if (motionOn()) scroll.smoothScrollTo(0, to) else scroll.scrollTo(0, to)
            }
        }
        val v = words.getChildAt(n) as? TextView ?: return
        val x = l.lines[n]
        val count = x.sung(at)
        if (count == sung) return
        sung = count
        v.setTextColor(dim)
        v.text = SpannableString(x.text).also { it.setSpan(ForegroundColorSpan(ink), 0, count, Spannable.SPAN_EXCLUSIVE_EXCLUSIVE) }
    }

    private fun clock(ms: Long): String {
        val s = ms / 1000
        return if (s >= 3600) "%d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60) else "%d:%02d".format(s / 60, s % 60)
    }

    private fun round(fill: Int, r: Int) = GradientDrawable().also { it.setColor(fill); it.cornerRadius = dp(r).toFloat() }

    private fun label(s: String, size: Float, color: Int, bold: Boolean) = TextView(this).also {
        it.text = s
        it.textSize = size
        it.setTextColor(color)
        it.typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
        it.setLineSpacing(0f, 1.15f)
    }

    private fun btn(icon: Int, says: String, primary: Boolean, go: () -> Unit) = ImageView(this).also {
        it.setImageResource(icon)
        it.scaleType = ImageView.ScaleType.CENTER
        it.imageTintList = ColorStateList.valueOf(if (primary) Color.BLACK else ink)
        it.background = RippleDrawable(ColorStateList.valueOf(0x44888888), round(if (primary) Color.WHITE else 0x22FFFFFF, 40), null)
        it.contentDescription = says
        it.setOnClickListener { go() }
    }
}
