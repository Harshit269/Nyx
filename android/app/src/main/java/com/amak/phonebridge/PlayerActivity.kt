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
    private lateinit var by: TextView
    private lateinit var stage: LyricStage
    private var coverAccent: Int? = null

    private var song = ""
    private var noMusic = false // no lyrics, because the laptop doesn't get this phone's music
    private var artShown: Bitmap? = null
    private var lyrics: SongLyrics? = null
    private var line = -2
    private var sung = -1
    private var touchedAt = 0L
    private var songAt = 0L // when there was last a song
    private var dragging = false
    private var shown = false

    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()

    private val tick = object : Runnable {
        override fun run() {
            follow()
            val s = NowPlaying.state
            // between two songs there's often none for a moment: only when it stays that way is it over
            if (s != null) songAt = SystemClock.uptimeMillis()
            else if (SystemClock.uptimeMillis() - songAt > 2000) { finish(); return }
            // words need a smoother clock than a progress bar, and a paused song none at all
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
        sheet = null // the old screen's looks went with it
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
        // a drawn look covers the whole screen (its edges are the screen's); its words go where the list would be
        stage = LyricStage(this)
        stage.now = { NowPlaying.state?.takeIf { it.length > 0 }?.now() ?: -1 }
        stage.playing = { NowPlaying.state?.playing == true }
        stage.length = { NowPlaying.state?.length ?: 0 }
        stage.onSeek = { ms -> if (NowPlaying.state?.canSeek == true) { touchedAt = 0; NowPlaying.seek(ms); follow() } }
        root.addView(stage, FrameLayout.LayoutParams(-1, -1))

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
        // the looks, as on the laptop: which one, its colour and the edges' glow
        val looks = ImageView(this)
        looks.setImageResource(R.drawable.ic_looks)
        looks.scaleType = ImageView.ScaleType.CENTER
        looks.contentDescription = "Lyrics looks"
        looks.background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), null, round(Color.WHITE, 24))
        looks.setOnClickListener { pickLook() }
        head.addView(looks, LinearLayout.LayoutParams(dp(48), dp(48)))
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
        useLook()
        if (side) page.addView(middle, LinearLayout.LayoutParams(0, -1, 1.2f).also { it.marginStart = dp(28) })
        else page.addView(middle, LinearLayout.LayoutParams(-1, 0, 1f).also { it.topMargin = dp(20); it.bottomMargin = dp(12) })

        seek = DotSeek(this)
        seek.contentDescription = "Position in the song"
        seek.onDrag = { dragging = it >= 0; if (it >= 0) now.text = clock(it) }
        seek.onSeek = { dragging = false; NowPlaying.seek(it); touchedAt = 0; follow() }
        controls.addView(seek, LinearLayout.LayoutParams(-1, -2))
        val times = LinearLayout(this)
        now = label("", 12f, dim, false)
        total = label("", 12f, dim, false)
        times.addView(now, LinearLayout.LayoutParams(0, -2, 1f))
        times.addView(total)
        controls.addView(times)

        val btns = LinearLayout(this)
        btns.gravity = Gravity.CENTER
        prev = btn(R.drawable.ic_prev, "Previous", false) { NowPlaying.command("prev") }
        play = btn(R.drawable.ic_play, "Play or pause", true) { NowPlaying.command("play_pause") }
        next = btn(R.drawable.ic_next, "Next", false) { NowPlaying.command("next") }
        btns.addView(prev, LinearLayout.LayoutParams(dp(60), dp(60)))
        btns.addView(play, LinearLayout.LayoutParams(dp(72), dp(72)).also { it.marginStart = dp(22); it.marginEnd = dp(22) })
        btns.addView(next, LinearLayout.LayoutParams(dp(60), dp(60)))
        controls.addView(btns, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(14) })
        // who the words are from; Unison asks for its name and the sender's, as links
        by = label("", 11f, dim, false).also {
            it.gravity = Gravity.CENTER
            it.maxLines = 2
            it.movementMethod = android.text.method.LinkMovementMethod.getInstance()
            it.setLinkTextColor(0xB3FFFFFF.toInt())
            it.highlightColor = 0
        }
        controls.addView(by, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) })
        root.addView(page, FrameLayout.LayoutParams(-1, -1))
        setContentView(root)
        middle.addOnLayoutChangeListener { v, _, _, _, _, _, _, _, _ ->
            // the middle's place on the screen, for the look's words
            val at = IntArray(2); val rootAt = IntArray(2)
            v.getLocationInWindow(at); root.getLocationInWindow(rootAt)
            val x = (at[0] - rootAt[0]).toFloat(); val y = (at[1] - rootAt[1]).toFloat()
            stage.area = android.graphics.RectF(x, y, x + v.width, y + v.height)
        }
    }

    override fun onResume() {
        super.onResume()
        if (NowPlaying.state == null) { finish(); return }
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
        val s = NowPlaying.state ?: return
        title.text = s.title
        artist.text = listOf(s.artist, s.app).filter { it.isNotEmpty() }.joinToString(" · ")
        if (artShown !== s.art || song.isEmpty()) {
            artShown = s.art
            if (s.art != null) {
                art.scaleType = ImageView.ScaleType.CENTER_CROP
                art.setImageBitmap(s.art)
                // tiny and stretched is a soft blur that costs nothing
                back.setImageBitmap(softBlur(s.art))
                coverAccent = LyricLooks.accentOf(s.art)
            } else {
                art.scaleType = ImageView.ScaleType.CENTER
                art.setImageResource(R.drawable.ic_music)
                back.setImageDrawable(null)
                coverAccent = null
            }
        }
        play.setImageResource(if (s.playing) R.drawable.ic_pause else R.drawable.ic_play)
        for ((b, on) in listOf(prev to s.canPrev, next to s.canNext)) { b.isEnabled = on; b.alpha = if (on) 1f else 0.35f }
        seek.length = s.length
        seek.canSeek = s.canSeek
        seek.visibility = if (s.length > 0) View.VISIBLE else View.INVISIBLE
        total.text = if (s.length > 0) clock(s.length) else ""
        // the words keep the screen awake only while they're moving
        if (s.playing) window.addFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        else window.clearFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        stage.cover = s.art
        stage.title = s.title
        stage.artist = s.artist
        stage.accent = accent()
        stage.invalidate()
        val key = s.title + "\n" + s.artist
        if (key != song || (noMusic && !MediaWatch.off(this))) { song = key; ask() }
        follow()
    }

    private fun accent() = when (LyricLooks.colour(this)) { "red" -> LyricLooks.RED; "white" -> 0xFFF2F2F2.toInt(); "custom" -> LyricLooks.custom(this); else -> coverAccent ?: LyricLooks.RED }

    /** Words without times can't be drawn as they're sung: say so in a drawn look, and point at the list. */
    private fun untimedNote() {
        val l = lyrics ?: return
        if (!l.timed && LyricLooks.look(this) != "list") tell("These lyrics aren't timed, so they're shown as a list.")
        else if (say.text.startsWith("These lyrics aren't timed")) tell("")
    }

    /** The list, or one of the drawn looks in its place. */
    private fun useLook() {
        val k = LyricLooks.look(this)
        val list = k == "list" || lyrics?.timed == false // words without times can only be read
        scroll.visibility = if (list) View.VISIBLE else View.GONE
        stage.visibility = if (list) View.GONE else View.VISIBLE
        stage.look = if (list) "stage" else k
        // Glow shows the cover big: the small one at the top would only repeat it
        art.visibility = if (k == "glow" && !list) View.GONE else View.VISIBLE
        stage.lyrics = lyrics
        stage.glow = LyricLooks.glow(this) / 100f
        stage.accent = accent()
        untimedNote()
    }

    private var sheet: View? = null

    /** The looks, as a sheet from the bottom: a tile for each, the colour, and the edges' glow. */
    private fun pickLook(animate: Boolean = true) {
        if (sheet != null) return
        val root = window.decorView.findViewById<FrameLayout>(android.R.id.content).getChildAt(0) as FrameLayout
        val scrim = FrameLayout(this)
        scrim.setBackgroundColor(0x99000000.toInt())
        scrim.setOnClickListener { closeLooks() }
        val panel = LinearLayout(this)
        panel.orientation = LinearLayout.VERTICAL
        panel.setPadding(dp(22), dp(22), dp(22), dp(28))
        panel.background = GradientDrawable().also { it.setColor(0xFF121212.toInt()); it.cornerRadii = floatArrayOf(dp(28).toFloat(), dp(28).toFloat(), dp(28).toFloat(), dp(28).toFloat(), 0f, 0f, 0f, 0f) }
        panel.isClickable = true
        val head = DotTextView(this, 2.6f)
        head.text = "LOOKS"
        head.color = Color.WHITE
        panel.addView(head, LinearLayout.LayoutParams(-2, -2))

        // a tile for each look: its name and a line about it; the one in use is lit
        val grid = android.widget.GridLayout(this)
        grid.columnCount = 2
        val now = LyricLooks.look(this)
        for (k in LyricLooks.ALL) {
            val parts = LyricLooks.name(k).split(": ", limit = 2)
            val tile = LinearLayout(this)
            tile.orientation = LinearLayout.VERTICAL
            tile.setPadding(dp(16), dp(14), dp(16), dp(14))
            val on = k == now
            tile.background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), round(if (on) Color.WHITE else 0xFF1E1E1E.toInt(), 18), null)
            tile.addView(label(parts[0], 16f, if (on) Color.BLACK else ink, true))
            tile.addView(label(parts.getOrElse(1) { "" }, 12.5f, if (on) 0xB3000000.toInt() else dim, false))
            tile.contentDescription = parts[0] + " look" + if (on) ", in use" else ""
            tile.setOnClickListener { LyricLooks.setLook(this, k); useLook(); closeLooks() }
            val lp = android.widget.GridLayout.LayoutParams(android.widget.GridLayout.spec(android.widget.GridLayout.UNDEFINED), android.widget.GridLayout.spec(android.widget.GridLayout.UNDEFINED, 1f))
            lp.width = 0
            lp.setMargins(dp(4), dp(4), dp(4), dp(4))
            grid.addView(tile, lp)
        }
        panel.addView(grid, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(16) })

        // colour: the cover's, red or white, as circles
        panel.addView(label("Colour", 13f, dim, false), LinearLayout.LayoutParams(-2, -2).also { it.topMargin = dp(20); it.marginStart = dp(4) })
        val colours = LinearLayout(this)
        colours.gravity = Gravity.CENTER_VERTICAL
        for ((k, fill) in listOf("cover" to (coverAccent ?: LyricLooks.RED), "red" to LyricLooks.RED, "white" to 0xFFF2F2F2.toInt(), "custom" to LyricLooks.custom(this))) {
            val chosen = LyricLooks.colour(this) == k
            val dot = View(this)
            dot.background = GradientDrawable().also { g ->
                g.shape = GradientDrawable.OVAL
                // custom: a ring of every colour round the one picked
                if (k == "custom") { g.gradientType = GradientDrawable.SWEEP_GRADIENT; g.colors = IntArray(7) { Color.HSVToColor(floatArrayOf(it * 60f % 360, 0.75f, 1f)) } } else g.setColor(fill)
                if (chosen) g.setStroke(dp(3), Color.WHITE)
            }
            dot.contentDescription = when (k) { "cover" -> "The cover's colour"; "red" -> "Red"; "white" -> "White"; else -> "Pick your own colour" } + if (chosen) ", chosen" else ""
            dot.setOnClickListener { LyricLooks.setColour(this, k); useLook(); closeLooks(); pickLook(animate = false) }
            colours.addView(dot, LinearLayout.LayoutParams(dp(40), dp(40)).also { it.marginEnd = dp(14) })
        }
        panel.addView(colours, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10); it.marginStart = dp(4) })
        // custom: eight ready colours, and a strip of every colour
        if (LyricLooks.colour(this) == "custom") {
            val picks = LinearLayout(this)
            picks.gravity = Gravity.CENTER_VERTICAL
            for (hex in listOf(0xFFEB2F37, 0xFFFF7A1A, 0xFFFFC83D, 0xFF3DD68C, 0xFF2EC4D6, 0xFF5B8CFF, 0xFF9B6BFF, 0xFFFF5FB4)) {
                val col = hex.toInt()
                val dot = View(this)
                dot.background = GradientDrawable().also { g -> g.shape = GradientDrawable.OVAL; g.setColor(col); if (LyricLooks.custom(this) == col) g.setStroke(dp(2), Color.WHITE) }
                dot.contentDescription = "Colour"
                dot.setOnClickListener { LyricLooks.setCustom(this, col); useLook(); closeLooks(); pickLook(animate = false) }
                // round, whatever the screen's width: a fixed size, with the room shared out between them
                if (picks.childCount > 0) picks.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f))
                picks.addView(dot, LinearLayout.LayoutParams(dp(32), dp(32)))
            }
            panel.addView(picks, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(16); it.marginStart = dp(4); it.marginEnd = dp(4) })
            val hue = HueBar(this)
            hue.show(LyricLooks.custom(this))
            hue.contentDescription = "Pick a colour"
            hue.onPick = { col -> LyricLooks.setCustom(this, col); useLook() }
            panel.addView(hue, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10); it.marginStart = dp(4); it.marginEnd = dp(4) })
        }

        // the edges' glow: a row of choices, the chosen one lit
        panel.addView(label("Edge glow", 13f, dim, false), LinearLayout.LayoutParams(-2, -2).also { it.topMargin = dp(20); it.marginStart = dp(4) })
        val glows = LinearLayout(this)
        for ((v, n) in listOf(0 to "Off", 15 to "Faint", 30 to "Soft", 60 to "Strong", 100 to "Full")) {
            val chosen = LyricLooks.glow(this) == v
            val pill = label(n, 13f, if (chosen) Color.BLACK else ink, true)
            pill.gravity = Gravity.CENTER
            pill.background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), round(if (chosen) Color.WHITE else 0xFF1E1E1E.toInt(), 18), null)
            pill.setOnClickListener { LyricLooks.setGlow(this, v); useLook(); closeLooks(); pickLook(animate = false) }
            glows.addView(pill, LinearLayout.LayoutParams(0, dp(40), 1f).also { it.marginEnd = dp(6) })
        }
        panel.addView(glows, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })

        val scroll = ScrollView(this)
        scroll.addView(panel)
        scrim.addView(scroll, FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM).also { it.topMargin = dp(80) })
        root.addView(scrim, FrameLayout.LayoutParams(-1, -1))
        sheet = scrim
        stage.blocked = true
        if (animate && motionOn()) {
            scrim.alpha = 0f
            scrim.animate().alpha(1f).setDuration(160).start()
            panel.translationY = dp(60).toFloat()
            panel.animate().translationY(0f).setDuration(240).setInterpolator(android.view.animation.DecelerateInterpolator()).start()
        }
    }

    private fun closeLooks() {
        val s = sheet ?: return
        sheet = null
        stage.blocked = false
        (s.parent as? FrameLayout)?.removeView(s)
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        if (sheet != null) closeLooks() else @Suppress("DEPRECATION") super.onBackPressed()
    }

    private fun ask() {
        noMusic = false
        lyrics = null
        stage.lyrics = null
        by.text = ""
        words.removeAllViews()
        line = -2
        tell("Looking for the lyrics…")
        // lyrics come through the laptop either way; for this phone's song it looks up the one this phone told it about
        if (NowPlaying.fromPhone && LinkService.linkKind.isEmpty()) { tell("The lyrics come through your laptop. Link it, then open this again."); return }
        if (NowPlaying.fromPhone && MediaWatch.off(this)) {
            noMusic = true
            tell(if (Music.phoneThere(this)) "The lyrics come through your laptop, and it doesn't take this phone's music: Nyx there > Settings."
                else "The lyrics come through your laptop. Switch on Phone music on laptop in Nyx's settings here.")
            return
        }
        LinkService.instance?.send(JSONObject().put("t", "get_lyrics").put("of", if (NowPlaying.fromPhone) "phone" else "laptop"))
        val asked = song
        main.postDelayed({ if (song == asked && lyrics == null && say.text == "Looking for the lyrics…") tell("The laptop didn't answer.") }, 30_000)
    }

    private fun tell(msg: String) { say.text = msg; say.visibility = if (msg.isEmpty()) View.GONE else View.VISIBLE }

    private fun got(o: JSONObject, l: SongLyrics?) {
        if (o.optString("title") + "\n" + o.optString("artist") != song) return // the last song's
        lyrics = l
        useLook() // the list for words without times, else the chosen look
        words.removeAllViews()
        line = -2
        tell(when {
            l != null -> ""
            o.optBoolean("instrumental") -> "Instrumental. Nothing to sing."
            o.optBoolean("error") -> "Couldn't reach the lyrics. Check the laptop's internet."
            else -> "No lyrics for this one."
        })
        if (l == null) return
        by.text = credit(SongLyrics.credit(o))
        untimedNote()
        for (x in l.lines) {
            val t = label(x.text, if (l.timed) 24f else 17f, if (l.timed && (NowPlaying.state?.length ?: 0) > 0) dim else ink, l.timed)
            t.setPadding(0, dp(if (l.timed) 9 else 4), 0, dp(if (l.timed) 9 else 4))
            if (l.timed) t.setOnClickListener { if (NowPlaying.state?.canSeek == true) { touchedAt = 0; NowPlaying.seek(x.start.toLong()); follow() } }
            words.addView(t, LinearLayout.LayoutParams(-1, -2))
        }
        words.setPadding(0, dp(if (l.timed) 40 else 8), 0, dp(if (l.timed) 240 else 24))
        scroll.scrollTo(0, 0)
        follow()
    }

    private fun credit(parts: List<Pair<String, String>>): CharSequence {
        val s = android.text.SpannableStringBuilder()
        for ((text, url) in parts) {
            val from = s.length
            s.append(text)
            if (url.isEmpty()) continue
            s.setSpan(object : android.text.style.ClickableSpan() {
                override fun onClick(v: View) {
                    try { startActivity(android.content.Intent(android.content.Intent.ACTION_VIEW, android.net.Uri.parse(url))) } catch (_: Exception) { }
                }
            }, from, s.length, Spannable.SPAN_EXCLUSIVE_EXCLUSIVE)
        }
        return s
    }

    private fun follow() {
        val s = NowPlaying.state ?: return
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
        return if (s >= 3600) "%d:%02d:%02d".format(java.util.Locale.ROOT, s / 3600, s / 60 % 60, s % 60) else "%d:%02d".format(java.util.Locale.ROOT, s / 60, s % 60)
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
