package com.amak.phonebridge

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Outline
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewOutlineProvider
import android.view.animation.DecelerateInterpolator
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast

/**
 * Nyx on the phone, in the laptop app's Nothing-style system: black canvas (or light,
 * following the phone), rounded tiles, dot-matrix type, one red accent.
 *
 * Three tabs: Home (a remote for the laptop: what plays there, its volume and brightness, the
 * things you use most, and how it's doing), Tools (everything else) and Settings.
 */
class MainActivity : Activity() {

    /** Design tokens, the same values as desktop/Colors.Dark.xaml and Colors.Light.xaml. */
    internal class Palette(dark: Boolean) {
        val canvas = if (dark) Color.parseColor("#000000") else Color.parseColor("#F2F2F2")
        val tile = if (dark) Color.parseColor("#111111") else Color.parseColor("#FFFFFF")
        val tile2 = if (dark) Color.parseColor("#1C1C1C") else Color.parseColor("#F0F0F0")
        val line = if (dark) Color.parseColor("#242424") else Color.parseColor("#E4E4E4")
        val ink = if (dark) Color.parseColor("#FFFFFF") else Color.parseColor("#0A0A0A")
        val onInk = if (dark) Color.parseColor("#000000") else Color.parseColor("#FFFFFF")
        val text2 = if (dark) Color.parseColor("#8C8C8C") else Color.parseColor("#6B6B6B")
        val dotOff = if (dark) Color.parseColor("#1E1E1E") else Color.parseColor("#E2E2E2")
        val red = Color.parseColor("#EB2F37")
        val ok = if (dark) Color.parseColor("#3DDC84") else Color.parseColor("#16A34A")
        val dark = dark
    }

    private lateinit var P: Palette

    private companion object {
        const val PICK_PICTURE = 42
        const val PICK_FILES = 43
        const val MIC_PERM = 52
        const val PHOTOS_PERM = 53
    }

    private val handler = Handler(Looper.getMainLooper())
    private val tick = object : Runnable {
        override fun run() {
            refresh()
            handler.postDelayed(this, 1000)
        }
    }

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density + 0.5f).toInt()
    private fun dpf(v: Float): Float = v * resources.displayMetrics.density

    // ------------------------------------------------------------------ views kept

    private lateinit var headPill: TextView
    private lateinit var headDot: PulseDot
    private lateinit var heroWord: DotTextView
    private lateinit var heroName: TextView
    private lateinit var heroBattery: LinearLayout
    private lateinit var heroBar: DotBar
    private lateinit var heroPct: TextView
    private lateinit var heroGo: TextView
    private lateinit var heroDetail: TextView
    private lateinit var bridgeSwitch: PillSwitch
    private lateinit var heroTop: View

    private lateinit var setupTile: LinearLayout
    private lateinit var requestsTile: LinearLayout
    private lateinit var requestsRows: LinearLayout
    private var requestsKey = ""
    private lateinit var setupRows: LinearLayout

    private lateinit var approvalBox: LinearLayout
    private lateinit var approvalText: TextView

    private val controlTiles = mutableListOf<View>()
    private lateinit var wakeTile: View
    private lateinit var findTile: View
    private lateinit var focusTitle: TextView
    private lateinit var focusSub: TextView
    private lateinit var focusChips: LinearLayout
    private var focusKey = ""
    private var focusSetNow: TextView? = null
    private var focusSetTimes: TextView? = null
    private var focusSetDnd: TextView? = null

    private lateinit var wallThumb: ImageView
    private lateinit var pictureText: TextView
    private lateinit var realWallpaper: TextView
    private lateinit var backToWall: TextView

    private lateinit var logList: LinearLayout

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base)
        val mode = Looks.mode(Looks.get(base), base.resources.configuration.uiMode)
        if (mode != base.resources.configuration.uiMode)
            applyOverrideConfiguration(Configuration().also { it.uiMode = mode })
    }

    private fun setLooks(v: String) {
        Looks.set(this, v)
        recreate()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val dark = (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
        P = Palette(dark)
        window.statusBarColor = P.canvas
        window.navigationBarColor = P.canvas
        @Suppress("DEPRECATION")
        window.decorView.systemUiVisibility = if (dark) 0 else
            View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR

        // on a wide screen (a tablet, or the phone on its side) Home and Settings are two columns
        homeViews = linkedMapOf("status" to hero(), "music" to laptopMusic(), "volume" to volumeCard(), "brightness" to brightCard(),
            "shortcuts" to shortcuts(), "controls" to controls(), "stats" to stats(), "log" to log())
        homeBox = LinearLayout(this)
        homeBox.orientation = LinearLayout.VERTICAL
        val home = page(listOf(header(), update(), approval(), setup(), requests()), emptyList(), emptyList(), homeBox)
        val tools = page(listOf(title("Tools"), text("Hold a tool to put it on Home.", 13f, P.text2)), toolGroups(), listOf(0, 1, 0, 1))
        val settings = page(listOf(title("Settings")),
            listOf(looks(), sharing(), music(), focusSettings(), liveSettings(), picture(), quick(), pairing(), updateSettings()), listOf(0, 0, 0, 0, 1, 1, 1, 1, 1),
            text("Nyx " + versionName() + "\nNo account and no Nyx server. Your messages, calls, photos and files go only between this phone and your laptop. " +
                "Online, Nyx asks GitHub for updates and YouTube for a video's picture; the laptop asks open lyrics services for a song's words. You can switch off the first two here.",
                12f, P.text2).also { it.gravity = Gravity.CENTER })
        pages = listOf(home, tools, settings)

        val stack = FrameLayout(this)
        for (p in pages) stack.addView(p, FrameLayout.LayoutParams(-1, -1))
        val root = LinearLayout(this)
        root.orientation = LinearLayout.VERTICAL
        root.setBackgroundColor(P.canvas)
        root.fitsSystemWindows = true
        root.addView(stack, LinearLayout.LayoutParams(-1, 0, 1f))
        val foot = FrameLayout(this)
        tabsView = tabBar()
        foot.addView(tabsView, FrameLayout.LayoutParams(-1, -1))
        editBar = homeEditBar()
        foot.addView(editBar, FrameLayout.LayoutParams(-1, -1))
        root.addView(foot, LinearLayout.LayoutParams(-1, dp(64)))
        setContentView(root)
        buildHome()
        showTab(savedInstanceState?.getInt("tab") ?: 0)
        updateAsked = savedInstanceState?.getLong("updateAsked") ?: 0L
        if (savedInstanceState == null) rise(pages[tab])
        handleMicStart(intent)
        handleAllowControl(intent)
        handleLaptopSound(intent)
        if (savedInstanceState == null && Pairing.current(this) == null &&
            !getSharedPreferences("ui", MODE_PRIVATE).getBoolean("welcomed", false))
            startActivity(Intent(this, SetupActivity::class.java))
    }

    /** Cards come up one after another. Nothing moves when Android's animations are off. */
    private fun rise(p: ScrollView) {
        if (!motionOn()) return
        val cards = (p.getChildAt(0) as LinearLayout).let { c -> (0 until c.childCount).map { c.getChildAt(it) } }
            .flatMap { v -> if (v === homeBox) (0 until homeBox.childCount).map { homeBox.getChildAt(it) } else listOf(v) }
        for ((i, v) in cards.withIndex()) {
            v.alpha = 0f
            v.translationY = dpf(18f)
            v.animate().alpha(1f).translationY(0f).setStartDelay(minOf(i, 8) * 45L).setDuration(320)
                .setInterpolator(DecelerateInterpolator(1.8f)).withEndAction { v.animate().setStartDelay(0) }.start()
        }
    }

    // -------------------------------------------------------------------- tabs

    private lateinit var pages: List<ScrollView>
    private val tabs = mutableListOf<LinearLayout>()
    private var tab = 0

    // ---------------------------------------------------------- Home as you arranged it

    private lateinit var homeViews: Map<String, View>
    private lateinit var homeBox: LinearLayout
    private lateinit var tabsView: View
    private lateinit var editBar: View
    private var editing = false
    private val cells = LinkedHashMap<String, FrameLayout>()
    private val cardNames = mapOf("status" to "Laptop", "music" to "Now playing", "volume" to "Laptop volume", "brightness" to "Laptop brightness",
        "shortcuts" to "Shortcuts", "controls" to "Control the laptop", "stats" to "How it's doing", "log" to "On and off")

    private fun homeCards() = HomeCards.parse(getSharedPreferences("ui", MODE_PRIVATE).getString("home", null))

    private fun saveHome(c: List<HomeCards.Card>) {
        getSharedPreferences("ui", MODE_PRIVATE).edit().putString("home", HomeCards.save(c)).apply()
        buildHome()
    }

    private fun buildHome() {
        for (v in homeViews.values) (v.parent as? android.view.ViewGroup)?.removeView(v)
        homeBox.removeAllViews()
        cells.clear()
        val cards = homeCards()
        fun cell(c: HomeCards.Card): FrameLayout {
            val f = FrameLayout(this)
            f.addView(homeViews.getValue(c.id), FrameLayout.LayoutParams(-1, -1).also { it.topMargin = dp(12) })
            if (editing) f.addView(editCover(c), FrameLayout.LayoutParams(-1, -1).also { it.topMargin = dp(12) })
            cells[c.id] = f
            return f
        }
        if (wide) {
            val two = LinearLayout(this)
            two.isBaselineAligned = false
            val cols = List(2) { LinearLayout(this).also { c -> c.orientation = LinearLayout.VERTICAL } }
            for ((i, c) in cards.filter { !it.hidden }.withIndex()) cols[i % 2].addView(cell(c), margins())
            for ((n, c) in cols.withIndex()) two.addView(c, LinearLayout.LayoutParams(0, -2, 1f).also { if (n == 1) it.marginStart = dp(12) })
            homeBox.addView(two, margins())
        } else for (line in HomeCards.rows(cards)) {
            if (line.size == 1) { homeBox.addView(cell(line[0]), margins()); continue }
            val r = LinearLayout(this)
            r.isBaselineAligned = false
            for ((i, c) in line.withIndex()) r.addView(cell(c), LinearLayout.LayoutParams(0, -1, 1f).also { if (i > 0) it.marginStart = dp(12) })
            homeBox.addView(r, margins())
        }
        if (editing) {
            val away = cards.filter { it.hidden }
            if (away.isNotEmpty()) homeBox.addView(group("Add to Home", away.map { c ->
                row(R.drawable.ic_grid, cardNames.getValue(c.id), "") { saveHome(HomeCards.hide(cards, c.id, false)) }.also { r -> valueOf(r, "+") }
            }), margins(top = 18))
            homeBox.addView(text("Drag a card to move it. Tools has more to put under Shortcuts: hold one there.", 13f, P.text2).also { it.gravity = Gravity.CENTER }, margins(top = 18))
        } else {
            val edit = button("Edit Home", primary = false, small = true)
            edit.setOnClickListener { editHome(true) }
            val box = LinearLayout(this)
            box.gravity = Gravity.CENTER
            box.addView(edit, LinearLayout.LayoutParams(-2, dp(44)))
            homeBox.addView(box, margins(top = 20))
        }
        renderShortcuts()
        fitCells()
    }

    /** A card with nothing to show (no music, say) takes no room, except while you're arranging. */
    private fun fitCells() {
        for ((id, f) in cells) {
            val want = if (editing || homeViews.getValue(id).visibility != View.GONE) View.VISIBLE else View.GONE
            if (f.visibility != want) f.visibility = want
        }
    }

    private fun editHome(on: Boolean) {
        if (editing == on) return
        editing = on
        tabsView.visibility = if (on) View.INVISIBLE else View.VISIBLE
        editBar.visibility = if (on) View.VISIBLE else View.GONE
        buildHome()
    }

    private fun homeEditBar(): View {
        val bar = LinearLayout(this)
        bar.gravity = Gravity.CENTER_VERTICAL
        bar.setPadding(dp(16), 0, dp(16), dp(6))
        val reset = button("Start over", primary = false)
        reset.setOnClickListener { saveHome(HomeCards.parse(null)) }
        val done = button("Done", primary = true)
        done.setOnClickListener { editHome(false) }
        bar.addView(reset, LinearLayout.LayoutParams(0, dp(48), 1f).also { it.marginEnd = dp(8) })
        bar.addView(done, LinearLayout.LayoutParams(0, dp(48), 1f))
        bar.visibility = View.GONE
        return bar
    }

    /** Over a card while arranging: its buttons, and the finger that drags it. */
    @SuppressLint("ClickableViewAccessibility")
    private fun editCover(c: HomeCards.Card): View {
        val cover = FrameLayout(this)
        fun frame(red: Boolean) = GradientDrawable().also {
            it.setColor((P.canvas and 0xFFFFFF) or 0xD6000000.toInt())
            it.cornerRadius = dpf(26f)
            it.setStroke(dp(2), if (red) P.red else P.text2, dpf(3f), dpf(5f))
        }
        cover.background = frame(false)
        cover.minimumHeight = dp(108)
        cover.isClickable = true
        val name = cardNames.getValue(c.id)
        cover.contentDescription = "$name card"
        val inner = LinearLayout(this)
        inner.orientation = LinearLayout.VERTICAL
        inner.gravity = Gravity.CENTER
        inner.addView(text(name, 15f, P.ink, bold = true).also { it.gravity = Gravity.CENTER; it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END })
        val btns = LinearLayout(this)
        btns.gravity = Gravity.CENTER
        fun b(sign: String, says: String, go: () -> Unit) {
            val v = text(sign, 17f, P.ink, bold = true)
            v.gravity = Gravity.CENTER
            v.contentDescription = says
            v.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile2, P.line, 20), null)
            v.setOnClickListener { go() }
            btns.addView(v, LinearLayout.LayoutParams(dp(38), dp(40)).also { it.marginStart = dp(1); it.marginEnd = dp(1) })
        }
        b("↑", "Move $name up") { saveHome(HomeCards.step(homeCards(), c.id, -1)) }
        b("↓", "Move $name down") { saveHome(HomeCards.step(homeCards(), c.id, 1)) }
        if (!wide && c.id in HomeCards.CAN_HALVE)
            b(if (c.half) "↔" else "½", if (c.half) "Make $name full width" else "Make $name half width") { saveHome(HomeCards.size(homeCards(), c.id)) }
        b("−", "Hide $name") { saveHome(HomeCards.hide(homeCards(), c.id, true)) }
        inner.addView(btns, margins(top = 8))
        cover.addView(inner, FrameLayout.LayoutParams(-1, -2, Gravity.CENTER))

        var x0 = 0f; var y0 = 0f; var scroll0 = 0
        var lifted = false
        var target: String? = null
        var lastX = 0f; var lastY = 0f
        val page by lazy { pages[0] }
        fun at(x: Float, y: Float): String? {
            val p = IntArray(2)
            return cells.entries.firstOrNull { (id, f) ->
                if (id == c.id) return@firstOrNull false
                f.getLocationOnScreen(p)
                x >= p[0] && x < p[0] + f.width && y >= p[1] && y < p[1] + f.height
            }?.key
        }
        fun paint(id: String?, red: Boolean) { (id?.let { cells[it] }?.getChildAt(1))?.background = frame(red) }
        fun follow() {
            val cell = cells[c.id] ?: return
            cell.translationX = lastX - x0
            cell.translationY = lastY - y0 + (page.scrollY - scroll0)
            val t = at(lastX, lastY)
            if (t != target) { paint(target, false); target = t; paint(t, true) }
        }
        val edge = object : Runnable { // near the top or bottom the page moves along
            override fun run() {
                if (!lifted) return
                val p = IntArray(2)
                page.getLocationOnScreen(p)
                val by = if (lastY < p[1] + dp(90)) -dp(9) else if (lastY > p[1] + page.height - dp(90)) dp(9) else 0
                if (by != 0) { page.scrollBy(0, by); follow() }
                cover.postDelayed(this, 16)
            }
        }
        cover.setOnTouchListener { v, e ->
            lastX = e.rawX; lastY = e.rawY
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { x0 = e.rawX; y0 = e.rawY; scroll0 = page.scrollY; v.postDelayed({
                    // held for a moment: it's being picked up (a quick swipe still scrolls the page)
                    if (v.isPressed && cells[c.id] != null && !lifted) {
                        lifted = true
                        scroll0 = page.scrollY
                        v.parent.requestDisallowInterceptTouchEvent(true)
                        v.performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS)
                        val cell = cells.getValue(c.id)
                        cell.elevation = dpf(12f)
                        cell.animate().scaleX(1.02f).scaleY(1.02f).setDuration(120).start()
                        (cell.parent as? View)?.elevation = dpf(12f)
                        v.post(edge)
                    } }, 180) }
                MotionEvent.ACTION_MOVE -> if (lifted) follow()
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> if (lifted) {
                    lifted = false
                    val t = if (e.actionMasked == MotionEvent.ACTION_UP) target else null
                    v.isPressed = false
                    v.post { if (t != null) saveHome(HomeCards.move(homeCards(), c.id, t)) else buildHome() }
                    return@setOnTouchListener true
                }
            }
            false
        }
        return cover
    }

    private val wide get() = resources.configuration.screenWidthDp >= 600

    /** [top] across, then [cards] (in two columns on a wide screen, [side] says which), then [end]. */
    private fun page(top: List<View>, cards: List<View>, side: List<Int>, end: View? = null): ScrollView {
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        col.setPadding(dp(if (wide) 28 else 16), dp(20), dp(if (wide) 28 else 16), dp(24))
        for ((i, v) in top.withIndex()) col.addView(v, margins(top = if (i == 0) 0 else if (v is TextView) 2 else 12, bottom = if (i == 0) 8 else 0))
        if (!wide) for (v in cards) col.addView(v, margins(top = 12))
        else {
            val two = LinearLayout(this)
            two.orientation = LinearLayout.HORIZONTAL
            two.isBaselineAligned = false
            for (n in 0..1) {
                val c = LinearLayout(this)
                c.orientation = LinearLayout.VERTICAL
                for ((i, v) in cards.withIndex()) if (side[i] == n) c.addView(v, margins(top = 12))
                two.addView(c, LinearLayout.LayoutParams(0, -2, 1f).also { if (n == 1) it.marginStart = dp(12) })
            }
            col.addView(two, margins())
        }
        if (end != null) col.addView(end, margins(top = if (end is TextView) 18 else 0))
        return ScrollView(this).also {
            it.isFillViewport = true
            it.isVerticalScrollBarEnabled = false
            it.addView(col)
        }
    }

    private fun title(value: String): View = text(value, 28f, P.ink, bold = true)

    private fun tabBar(): View {
        val bar = LinearLayout(this)
        bar.orientation = LinearLayout.HORIZONTAL
        bar.setPadding(dp(16), dp(4), dp(16), dp(4))
        val items = listOf("Home" to R.drawable.ic_home, "Tools" to R.drawable.ic_grid, "Settings" to R.drawable.ic_sliders)
        for ((i, item) in items.withIndex()) {
            val t = LinearLayout(this)
            t.orientation = LinearLayout.VERTICAL
            t.gravity = Gravity.CENTER
            t.isClickable = true
            t.isFocusable = true
            t.contentDescription = item.first
            t.background = RippleDrawable(ColorStateList.valueOf(P.line), null, rounded(P.ink, 0, 20))
            val icon = ImageView(this)
            icon.setImageResource(item.second)
            t.addView(icon, LinearLayout.LayoutParams(dp(22), dp(22)))
            t.addView(text(item.first, 12f, P.ink, bold = true), wrap(top = 3))
            t.setOnClickListener { if (tab == i) pages[i].smoothScrollTo(0, 0) else showTab(i) }
            tabs.add(t)
            bar.addView(t, LinearLayout.LayoutParams(0, -1, 1f))
        }
        return bar
    }

    private fun showTab(i: Int) {
        val n = i.coerceIn(0, pages.size - 1)
        val changed = n != tab
        val way = if (n > tab) 1 else -1
        tab = n
        for ((j, p) in pages.withIndex()) p.visibility = if (j == n) View.VISIBLE else View.GONE
        for ((j, t) in tabs.withIndex()) {
            val color = if (j == n) P.ink else P.text2
            t.isSelected = j == n
            (t.getChildAt(0) as ImageView).imageTintList = ColorStateList.valueOf(color)
            (t.getChildAt(1) as TextView).setTextColor(color)
        }
        if (!changed) return
        if (!motionOn()) return
        pages[n].alpha = 0f
        pages[n].translationX = dpf(28f) * way
        pages[n].animate().alpha(1f).translationX(0f).setDuration(200).setInterpolator(DecelerateInterpolator()).start()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putInt("tab", tab)
        outState.putLong("updateAsked", updateAsked)
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        @Suppress("DEPRECATION")
        if (editing) editHome(false) else if (tab != 0) showTab(0) else super.onBackPressed()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleMicStart(intent)
        handleAllowControl(intent)
        handleLaptopSound(intent)
    }

    // ------------------------------------------------------------ microphone

    private var photosButton: TextView? = null
    private var callsButton: TextView? = null

    private fun photosLabel() = if (PhotoShare.allowed(this)) "On" else "Off"

    /** Recent photos and screenshots on the laptop: asks Android for photo access once. */
    private fun togglePhotos() {
        val perms = if (android.os.Build.VERSION.SDK_INT >= 34)
            arrayOf(PhotoShare.permission(), android.Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
        else arrayOf(PhotoShare.permission())
        if (PhotoShare.allowed(this)) {
            // Android 14+: "Select photos" lets the laptop see only the ones you picked
            val some = checkSelfPermission(PhotoShare.permission()) != PackageManager.PERMISSION_GRANTED
            val d = android.app.AlertDialog.Builder(this)
                .setTitle("Photos on laptop")
                .setMessage((if (some) "Your laptop sees only the photos you picked. " else "") +
                    "It shows your photo albums as small previews, and gets a full picture only when you click it there. To stop, remove Nyx's photo access in Android's settings.")
                .setPositiveButton("Open settings") { _, _ ->
                    startActivity(Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        android.net.Uri.fromParts("package", packageName, null)))
                }
                .setNegativeButton("Keep on", null)
            if (some) d.setNeutralButton("Choose photos") { _, _ -> requestPermissions(perms, PHOTOS_PERM) }
            d.keep()
            return
        }
        requestPermissions(perms, PHOTOS_PERM)
    }

    private lateinit var micButton: TextView // the microphone tile's label

    /** The laptop's "Use as microphone" notification was tapped: start (Nyx is on screen now, so Android allows it). */
    private fun handleMicStart(i: Intent?) {
        if (i?.action != MicService.ACTION_START) return
        i.action = null
        // any app may open Nyx with this, so it counts only right after the laptop really asked
        if (!MicService.offered) { toast("The laptop isn't asking for the microphone any more."); return }
        startMic()
    }

    private fun startMic() {
        if (checkSelfPermission(android.Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(android.Manifest.permission.RECORD_AUDIO), MIC_PERM)
            return
        }
        MicService.start(this)
        micButton.postDelayed({ refreshMicButton() }, 400)
    }

    private fun toggleMic() {
        if (MicService.running) MicService.stop(this) else startMic()
        micButton.postDelayed({ refreshMicButton() }, 400)
    }

    private lateinit var controlButton: TextView

    /** Android shows "Allow restricted settings" only after the switch was tried once, so: switch first, then unlock. */
    private fun controlUnlockNext() = Build.VERSION.SDK_INT >= 33 && !ControlService.enabled(this) &&
        getSharedPreferences("ui", MODE_PRIVATE).getBoolean("tried_control", false)

    private fun handleAllowControl(i: Intent?) {
        if (i?.getBooleanExtra(ControlSwitch.EXTRA_ALLOW, false) != true) return
        i.removeExtra(ControlSwitch.EXTRA_ALLOW)
        allowControl()
    }

    /** Taps from the laptop need Nyx's accessibility switch on; Android 13+ may lock it first. */
    private fun allowControl() {
        // Android's pages here carry strong warnings: say what to tap and why it's safe, and wait
        // for the person to read it (a toast is gone before they've understood it)
        if (controlUnlockNext()) {
            explain("Unlock laptop control",
                "Android locks this for apps that aren't from the Play Store.\n\nOn the next page, tap ⋮ at the top right, then Allow restricted settings. Then come back here and press Allow laptop control again.") {
                // the next press goes back to the switch, so nobody is sent round in circles
                getSharedPreferences("ui", MODE_PRIVATE).edit().putBoolean("tried_control", false).apply()
                startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, android.net.Uri.parse("package:$packageName")))
            }
            return
        }
        explain("Allow laptop control",
            "So you can tap and swipe on this phone from the laptop's mirror window.\n\n" +
            "Android calls this an accessibility service and shows a strong warning. Nyx uses it only while the mirror is open and reads nothing on your screen.\n\nSome bank apps don't open while it's on. Plug the phone into the laptop once with USB debugging on, and Nyx switches it on and off by itself; else switch it off here when you're done.\n\n" +
            "On the next page, tap Nyx: control from laptop and switch it on." +
            (if (Build.VERSION.SDK_INT >= 33) " If it's greyed out, tap it once, come back here and press Unlock laptop control." else "")) {
            getSharedPreferences("ui", MODE_PRIVATE).edit().putBoolean("tried_control", true).apply()
            ControlSwitch.openSwitch(this)
        }
    }

    private fun explain(title: String, text: String, go: () -> Unit) {
        android.app.AlertDialog.Builder(this)
            .setTitle(title)
            .setMessage(text)
            .setPositiveButton("Open settings") { _, _ -> go(); refreshMicButton() }
            .setNegativeButton("Not now", null)
            .keep()
    }

    private fun refreshMicButton() {
        if (::controlButton.isInitialized) {
            controlButton.visibility = if (ControlService.enabled(this) || ControlSwitch.canToggle(this)) View.GONE else View.VISIBLE
            controlButton.text = if (controlUnlockNext()) "Unlock laptop control" else "Allow laptop control"
        }
        if (::micButton.isInitialized) micButton.text = if (MicService.running) "Stop microphone" else "Microphone"
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == PHOTOS_PERM) {
            photosButton?.text = photosLabel()
            if (PhotoShare.allowed(this)) {
                PhotoShare.start(this)
                PhotoShare.sendList(this) // the laptop's photo card fills in now
                PhotoShare.sendAlbums(this) // and its Photos page, instead of "No photos yet" until Refresh
                toast("Your photos now show on the laptop.")
            } else toast("Nyx needs photo access to show your photos on the laptop.")
        }
        if (requestCode == MIC_PERM) {
            if (grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) startMic()
            else toast("Nyx needs the microphone permission to be the laptop's microphone.")
        }
    }

    // opening Nyx sends what you just copied to the laptop (only the app in front may read the clipboard)
    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) ClipShare.sendCurrent(this, onlyIfNew = true)
        // beside Settings (split screen, DeX, a foldable) Nyx is never paused: coming back is only this
        if (hasFocus) refreshMicButton()
    }

    override fun onResume() {
        super.onResume()
        // watching for copies has to start (or restart) while Nyx is in front on Android 13+
        ClipAuto.start(this, inFront = true)
        Announce.inFront = true
        PcState.onChange = { renderPc() }
        PcState.onRefused = { toast("Control from the phone is off on the laptop: Nyx > Settings there.") }
        PcState.onSilent = { toast("The laptop didn't answer.") }
        PcState.watch(true, false)
        renderPc()
        autoClipButton?.text = autoClipLabel()
        photosButton?.text = photosLabel()
        liveRefresh?.invoke() // back from Android's own switch for them
        ControlSwitch.back(this)
        refreshMicButton()
        // the bridge should be on but isn't (killed, or an update stopped it): bring it back
        if (bridgeRunning()) BridgeRestart.remember(this, true)
        else if (BridgeRestart.wanted(this)) toggleBridge()
        if (LinkService.instance == null) AudioCapture.restoreIfLeftMuted(this) // ended halfway through sharing sound
        handler.post(tick)
        LinkService.onLaptopEvent = { onLaptopEvent(it) }
        Updates.onChange = { renderUpdate() }
        Updates.schedule(this)
        Updates.checkIfDue(this)
        renderUpdate()
        resumeUpdate()
        LaptopMedia.onChange = { renderLaptopMusic() }
        CallSound.onChange = { renderCalls() }
        renderCalls()
        renderLaptopMusic()
        renderLaptop()
        renderApproval()
        loadThumb()
        LinkService.instance?.requestPowerLog()
        // back from the All files access switch: send the real wallpaper straight away
        val canRead = Wallpaper.canReadWallpaper()
        if (canRead && !hadWallpaperAccess) LinkService.instance?.sendWallpaper()
        hadWallpaperAccess = canRead
    }

    private var hadWallpaperAccess = false

    override fun onPause() {
        super.onPause()
        handler.removeCallbacks(tick)
        Announce.inFront = false
        PcState.onChange = null
        PcState.onRefused = null
        PcState.onSilent = null
        PcState.watch(false)
        LinkService.onLaptopEvent = null
        LaptopMedia.onChange = null
        CallSound.onChange = null
        Updates.onChange = null
    }

    // ---------------------------------------------------------------- sections

    private lateinit var updateTile: LinearLayout
    private lateinit var updateTitle: TextView
    private lateinit var updateText: TextView
    private lateinit var updateGo: TextView
    private lateinit var updateState: TextView
    private lateinit var updateAuto: TextView
    /** When you were sent to Android's "install unknown apps" switch. Kept with the screen: Android 11+ ends Nyx when you change it. */
    private var updateAsked = 0L

    /** "Nyx 1.6.0 is available": on top until it's installed. */
    private fun update(): View {
        val t = tile()
        updateTile = t
        t.addView(caption("Update", P.red))
        updateTitle = text("", 17f, P.ink, bold = true)
        t.addView(updateTitle, margins(top = 8))
        updateText = text("", 13f, P.text2)
        t.addView(updateText, margins(top = 6))
        val row = LinearLayout(this)
        row.orientation = LinearLayout.HORIZONTAL
        val news = button("What's new", primary = false)
        news.setOnClickListener {
            Updates.available(this)?.let {
                try { startActivity(Intent(Intent.ACTION_VIEW, android.net.Uri.parse(it.page))) } catch (e: Exception) { toast("No browser to open it with.") }
            }
        }
        updateGo = button("Update", primary = true)
        updateGo.setOnClickListener { startUpdate() }
        row.addView(news, LinearLayout.LayoutParams(0, dp(48), 1f).also { it.marginEnd = dp(8) })
        row.addView(updateGo, LinearLayout.LayoutParams(0, dp(48), 1f))
        t.addView(row, margins(top = 14))
        t.visibility = View.GONE
        return t
    }

    private fun updateSettings(): View {
        val t = tile()
        t.addView(caption("Updates"))
        updateState = text("", 13f, P.text2)
        t.addView(updateState, margins(top = 8, bottom = 4))
        val daily = row(R.drawable.ic_refresh, "Check once a day", "Asks GitHub for the newest version") { Updates.setAuto(this, !Updates.auto(this)); renderUpdate() }
        updateAuto = valueOf(daily, "")
        t.addView(daily)
        t.addView(divider())
        t.addView(row(R.drawable.ic_check, "Check now", "Looks for a newer Nyx") { Updates.check(this, byHand = true) })
        return t
    }

    private fun renderUpdate() {
        if (!::updateTile.isInitialized) return
        val r = Updates.available(this)
        updateTile.visibility = if (r == null) View.GONE else View.VISIBLE
        if (r != null) {
            updateTitle.text = "Nyx ${r.version} is available"
            updateText.text = Updates.status.ifEmpty { "You have ${versionName()}. Your pairing and settings stay as they are." }
            updateGo.isEnabled = !Updates.busy
            updateGo.alpha = if (Updates.busy) 0.4f else 1f
        }
        updateAuto.text = if (Updates.auto(this)) "On" else "Off"
        val at = Updates.lastChecked(this)
        updateState.text = when {
            r != null -> "Nyx ${r.version} is available. You have ${versionName()}."
            Updates.status.isNotEmpty() -> Updates.status
            at > 0 -> "Nyx ${versionName()} is up to date. Last checked " + dayAndClock(at, "d MMM") + "."
            else -> "You have Nyx ${versionName()}. The check asks GitHub for the newest version and nothing else."
        }
    }

    private fun startUpdate() {
        val r = Updates.available(this) ?: return
        if (!packageManager.canRequestPackageInstalls()) {
            android.app.AlertDialog.Builder(this)
                .setTitle("Let Nyx install its update")
                .setMessage("Android asks once: on the next screen, allow Nyx to install apps. Nyx uses it only to update itself, and Android still asks you each time.")
                .setPositiveButton("Open settings") { _, _ ->
                    updateAsked = android.os.SystemClock.elapsedRealtime()
                    try {
                        startActivity(Intent(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, android.net.Uri.fromParts("package", packageName, null)))
                    } catch (e: Exception) { updateAsked = 0; toast("Open Android's settings and allow Nyx to install unknown apps.") }
                }
                .setNegativeButton("Not now", null)
                .keep()
            return
        }
        Updates.clearNotice(this)
        Updates.install(this, r)
    }

    /** Back from Android's "install unknown apps" switch: carry on. */
    private fun resumeUpdate() {
        val asked = updateAsked
        updateAsked = 0
        if (Updates.carryOn(asked, android.os.SystemClock.elapsedRealtime()) && packageManager.canRequestPackageInstalls()) startUpdate()
    }

    private lateinit var musicTile: LinearLayout
    private lateinit var musicArt: ImageView
    private lateinit var musicBack: ImageView
    private lateinit var musicShade: View
    private lateinit var musicCap: TextView
    private lateinit var musicSeek: DotSeek
    private var musicArtShown: Bitmap? = null
    private lateinit var musicTitle: TextView
    private lateinit var musicArtist: TextView
    private lateinit var musicPrev: ImageView
    private lateinit var musicPlay: ImageView
    private lateinit var musicNext: ImageView

    /** What's playing on the laptop, with play/pause and skip. Only shown while something is. */
    private fun laptopMusic(): View {
        val t = tile()
        musicTile = t
        t.setPadding(0, 0, 0, 0)
        t.clipToOutline = true
        val box = FrameLayout(this)
        musicBack = ImageView(this)
        musicBack.scaleType = ImageView.ScaleType.CENTER_CROP
        musicBack.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        val inner = LinearLayout(this)
        inner.orientation = LinearLayout.VERTICAL
        inner.setPadding(dp(20), dp(18), dp(20), dp(18))
        musicShade = View(this)
        // the card decides the height; the cover behind only fills it
        box.addView(FillBehind(this, musicBack), FrameLayout.LayoutParams(-1, -1))
        box.addView(FillBehind(this, musicShade), FrameLayout.LayoutParams(-1, -1))
        box.addView(inner, FrameLayout.LayoutParams(-1, -2))
        t.addView(box)
        musicCap = caption("Playing on your laptop")
        inner.addView(musicCap)
        val row = LinearLayout(this)
        row.orientation = LinearLayout.HORIZONTAL
        row.gravity = Gravity.CENTER_VERTICAL
        musicArt = ImageView(this)
        musicArt.scaleType = ImageView.ScaleType.CENTER_CROP
        musicArt.background = rounded(P.tile2, 0, 14)
        musicArt.outlineProvider = object : ViewOutlineProvider() {
            override fun getOutline(v: View, o: Outline) = o.setRoundRect(0, 0, v.width, v.height, dpf(14f))
        }
        musicArt.clipToOutline = true
        row.addView(musicArt, LinearLayout.LayoutParams(dp(64), dp(64)))
        val texts = LinearLayout(this)
        texts.orientation = LinearLayout.VERTICAL
        musicTitle = text("", 17f, P.ink, bold = true).also { it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END }
        musicArtist = text("", 13f, P.text2).also { it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END }
        texts.addView(musicTitle)
        texts.addView(musicArtist, margins(top = 2))
        row.addView(texts, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(14) })
        inner.addView(row, margins(top = 12))
        musicSeek = DotSeek(this)
        musicSeek.ink = P.ink; musicSeek.off = (P.ink and 0xFFFFFF) or 0x38000000; musicSeek.red = P.red
        musicSeek.contentDescription = "Position in the song"
        musicSeek.onSeek = { NowPlaying.seek(it) }
        inner.addView(musicSeek, margins(top = 8))

        val btns = LinearLayout(this)
        btns.orientation = LinearLayout.HORIZONTAL
        musicPrev = mediaButton(R.drawable.ic_prev, primary = false, "Previous") { NowPlaying.command("prev") }
        musicPlay = mediaButton(R.drawable.ic_play, primary = true, "Play or pause") { NowPlaying.command("play_pause") }
        musicNext = mediaButton(R.drawable.ic_next, primary = false, "Next") { NowPlaying.command("next") }
        for ((i, b) in listOf(musicPrev, musicPlay, musicNext).withIndex())
            btns.addView(b, LinearLayout.LayoutParams(0, dp(48), 1f).also { if (i > 0) it.marginStart = dp(8) })
        inner.addView(btns, margins(top = 8))
        val lyrics = button("Lyrics", primary = false, small = true)
        lyrics.setOnClickListener { openPlayer() }
        btns.addView(lyrics, LinearLayout.LayoutParams(0, dp(48), 1.4f).also { it.marginStart = dp(8) })
        row.setOnClickListener { openPlayer() }
        row.contentDescription = "Open the player"
        t.visibility = View.GONE
        return t
    }

    private fun openPlayer() = startActivity(Intent(this, PlayerActivity::class.java))

    /** As big as its neighbour makes the row, never asking for room itself. */
    private class FillBehind(c: Context, v: View) : FrameLayout(c) {
        init { addView(v, LayoutParams(-1, -1)); isClickable = false }
        override fun onMeasure(w: Int, h: Int) {
            if (View.MeasureSpec.getMode(h) == View.MeasureSpec.EXACTLY) super.onMeasure(w, h)
            else { super.onMeasure(w, View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.EXACTLY)) }
        }
    }

    private fun mediaButton(icon: Int, primary: Boolean, label: String, onClick: () -> Unit): ImageView {
        val b = ImageView(this)
        b.setImageResource(icon)
        b.scaleType = ImageView.ScaleType.CENTER
        b.imageTintList = ColorStateList.valueOf(if (primary) P.onInk else P.ink)
        b.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(if (primary) P.ink else P.tile2, 0, 24), null)
        b.contentDescription = label
        b.isClickable = true
        b.setOnClickListener { onClick() }
        pressable(b)
        return b
    }

    private fun renderLaptopMusic() {
        if (!::musicTile.isInitialized) return
        val s = NowPlaying.state
        musicTile.visibility = if (s == null) View.GONE else View.VISIBLE
        fitCells()
        if (s == null) return
        musicCap.text = (if (NowPlaying.fromPhone) "Playing on this phone" else "Playing on your laptop").uppercase()
        musicTitle.text = s.title
        musicArtist.text = listOf(s.artist, s.app).filter { it.isNotEmpty() }.joinToString(" · ")
        if (s.art != null) { musicArt.setImageBitmap(s.art); musicArt.scaleType = ImageView.ScaleType.CENTER_CROP }
        else { musicArt.setImageResource(R.drawable.ic_speaker); musicArt.scaleType = ImageView.ScaleType.CENTER }
        // the icon is drawn in white, which a light card swallows
        musicArt.imageTintList = if (s.art != null) null else ColorStateList.valueOf(P.ink)
        // the cover's own colours behind: tiny and stretched is a soft blur that costs nothing
        if (musicArtShown !== s.art) {
            musicArtShown = s.art
            if (s.art == null) { musicBack.setImageDrawable(null); musicShade.background = null }
            else {
                musicBack.setImageBitmap(softBlur(s.art))
                musicShade.setBackgroundColor((P.tile and 0xFFFFFF) or (if (P.dark) 0x8C000000.toInt() else 0xA6000000.toInt()))
            }
            val soft = if (s.art == null) P.text2 else (P.ink and 0xFFFFFF) or 0xB8000000.toInt()
            musicCap.setTextColor(soft)
            musicArtist.setTextColor(soft)
        }
        musicSeek.length = s.length
        musicSeek.canSeek = s.canSeek
        musicSeek.pos = s.now()
        musicSeek.visibility = if (s.length > 0) View.VISIBLE else View.GONE
        musicPlay.setImageResource(if (s.playing) R.drawable.ic_pause else R.drawable.ic_play)
        musicPrev.alpha = if (s.canPrev) 1f else 0.35f; musicPrev.isEnabled = s.canPrev
        musicNext.alpha = if (s.canNext) 1f else 0.35f; musicNext.isEnabled = s.canNext
    }

    private fun header(): View {
        val row = LinearLayout(this)
        row.orientation = LinearLayout.HORIZONTAL
        row.gravity = Gravity.CENTER_VERTICAL
        val logo = DotTextView(this, 3.4f)
        logo.color = P.ink
        logo.text = "NYX"
        row.addView(logo)
        row.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f))

        val pill = LinearLayout(this)
        pill.orientation = LinearLayout.HORIZONTAL
        pill.gravity = Gravity.CENTER_VERTICAL
        pill.setPadding(dp(8), 0, dp(14), 0)
        pill.background = rounded(P.tile, P.line, 18)
        headDot = PulseDot(this)
        pill.addView(headDot, LinearLayout.LayoutParams(dp(20), dp(20)))
        headPill = text("", 12f, P.ink, bold = true)
        headPill.letterSpacing = 0.08f
        headPill.setTextSize(android.util.TypedValue.COMPLEX_UNIT_PX, minOf(headPill.textSize, dpf(15f))) // its pill has one height
        pill.addView(headPill, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).also { it.marginStart = dp(4) })
        // tap: choose how to link, Wi-Fi or the USB cable (the laptop does the switching)
        pill.isClickable = true
        pill.contentDescription = "Choose Wi-Fi or USB link"
        pill.setOnClickListener { chooseLink() }
        pressable(pill)
        row.addView(pill, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(36)))

        val look = ImageView(this)
        look.setImageResource(if (P.dark) R.drawable.ic_sun else R.drawable.ic_moon)
        look.imageTintList = ColorStateList.valueOf(P.ink)
        look.setPadding(dp(9), dp(9), dp(9), dp(9))
        look.background = rounded(P.tile, P.line, 18)
        look.isClickable = true
        look.isFocusable = true
        look.contentDescription = if (P.dark) "Switch to light" else "Switch to dark"
        look.setOnClickListener { setLooks(if (P.dark) Looks.LIGHT else Looks.DARK) }
        pressable(look)
        row.addView(look, LinearLayout.LayoutParams(dp(36), dp(36)).also { it.marginStart = dp(8) })
        return row
    }

    private fun chooseLink() {
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) {
            toast("Not linked yet. Once the laptop is linked, you can pick Wi-Fi or the USB cable here.")
            return
        }
        // an icon per way, a red dot on the one in use
        val sheet = tile()
        sheet.addView(caption("Link to the laptop"))
        fun option(icon: Int, title: String, sub: String, kind: String) {
            val current = if (kind == "usb") LinkService.linkKind == "USB" else LinkService.linkKind == "Wi-Fi"
            val row = LinearLayout(this)
            row.orientation = LinearLayout.HORIZONTAL
            row.gravity = Gravity.CENTER_VERTICAL
            row.setPadding(dp(12), dp(12), dp(14), dp(12))
            row.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(if (current) P.tile2 else P.tile, 0, 18), null)
            row.isClickable = true
            val iconBox = android.widget.FrameLayout(this)
            iconBox.background = rounded(if (current) P.tile else P.tile2, 0, 20)
            val img = ImageView(this)
            img.setImageResource(icon)
            img.imageTintList = ColorStateList.valueOf(P.ink)
            iconBox.addView(img, android.widget.FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER))
            row.addView(iconBox, LinearLayout.LayoutParams(dp(40), dp(40)))
            val words = LinearLayout(this)
            words.orientation = LinearLayout.VERTICAL
            words.addView(text(title, 16f, P.ink, bold = true))
            words.addView(text(sub, 13f, P.text2), margins(top = 2))
            row.addView(words, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(14) })
            if (current) {
                val dot = View(this)
                dot.background = android.graphics.drawable.GradientDrawable().also { it.shape = android.graphics.drawable.GradientDrawable.OVAL; it.setColor(P.red) }
                row.addView(dot, LinearLayout.LayoutParams(dp(9), dp(9)).also { it.marginStart = dp(10) })
            }
            row.setOnClickListener {
                openSheet?.dismiss()
                if (current) return@setOnClickListener
                svc.send(org.json.JSONObject().put("t", "link_prefer").put("kind", kind))
                Requests.add("link_" + kind, if (kind == "usb") "Switch to USB cable" else "Switch to Wi-Fi")
                renderRequests()
            }
            pressable(row)
            sheet.addView(row, margins(top = 10))
        }
        option(R.drawable.ic_wifi, "Wi-Fi", "Links by itself on the same Wi-Fi", "wifi")
        option(R.drawable.ic_plug, "USB cable", "Through the cable, steady and fast", "usb")
        showSheet(sheet)
    }

    private fun hero(): View {
        val t = tile()
        val top = LinearLayout(this)
        top.orientation = LinearLayout.HORIZONTAL
        top.gravity = Gravity.CENTER_VERTICAL
        heroName = text("", 15f, P.ink, bold = true)
        top.addView(heroName, LinearLayout.LayoutParams(0, -2, 1f))
        val sw = LinearLayout(this)
        sw.orientation = LinearLayout.HORIZONTAL
        sw.gravity = Gravity.CENTER
        sw.addView(text("Bridge", 12f, P.text2).also { it.maxLines = 1 }, LinearLayout.LayoutParams(-2, -2).also { it.marginEnd = dp(10) })
        bridgeSwitch = PillSwitch(this).also {
            it.ink = P.ink; it.track = P.line; it.canvasColor = P.onInk; it.red = P.red
            it.onToggle = { toggleBridge() }
            it.says = "Bridge"
        }
        sw.addView(bridgeSwitch, LinearLayout.LayoutParams(dp(58), dp(34)))
        sw.setOnClickListener { toggleBridge() } // a bigger place to tap; screen readers use the switch itself
        sw.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        top.addView(sw, LinearLayout.LayoutParams(-2, dp(48)))
        t.addView(top)
        heroTop = top
        heroWord = DotTextView(this, 5f)
        heroWord.fit = true
        heroWord.color = P.ink
        heroWord.offColor = P.dotOff
        t.addView(heroWord, margins(top = 10))
        heroDetail = text("", 14f, P.text2)
        t.addView(heroDetail, margins(top = 14))
        heroBattery = LinearLayout(this)
        heroBattery.orientation = LinearLayout.HORIZONTAL
        heroBattery.gravity = Gravity.CENTER_VERTICAL
        heroBar = DotBar(this)
        heroBar.ink = P.ink; heroBar.off = P.dotOff
        heroBattery.addView(heroBar, LinearLayout.LayoutParams(0, -2, 1f))
        heroPct = text("", 13f, P.ink, bold = true)
        heroBattery.addView(heroPct, LinearLayout.LayoutParams(-2, -2).also { it.marginStart = dp(12) })
        heroBattery.visibility = View.GONE
        t.addView(heroBattery, margins(top = 12))
        heroGo = button("", primary = true)
        heroGo.visibility = View.GONE
        t.addView(heroGo, LinearLayout.LayoutParams(-1, dp(56)).also { it.topMargin = dp(16) })
        return t
    }

    private lateinit var volumeTile: LinearLayout
    private lateinit var brightTile: LinearLayout
    private lateinit var volume: DotSlider
    private lateinit var volumeText: TextView
    private lateinit var muteBtn: ImageView
    private lateinit var bright: DotSlider
    private lateinit var brightText: TextView

    /** Icon, name and value over a dot slider. */
    private fun sliderCard(icon: Int, says: String, value: TextView, slider: DotSlider): Pair<LinearLayout, ImageView> {
        val t = tile()
        val r = LinearLayout(this)
        r.orientation = LinearLayout.HORIZONTAL
        r.gravity = Gravity.CENTER_VERTICAL
        val i = ImageView(this)
        i.setImageResource(icon)
        i.imageTintList = ColorStateList.valueOf(P.ink)
        i.setPadding(dp(11), dp(11), dp(11), dp(11))
        r.addView(i, LinearLayout.LayoutParams(dp(44), dp(44)).also { it.marginStart = -dp(11) })
        r.addView(text(says, 15f, P.ink, bold = true).also { it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END }, LinearLayout.LayoutParams(0, -2, 1f))
        r.addView(value)
        t.addView(r)
        t.addView(slider, margins())
        t.setPadding(dp(18), dp(10), dp(18), dp(12))
        t.visibility = View.GONE
        return t to i
    }

    private fun volumeCard(): View {
        volumeText = text("", 14f, P.text2, bold = true)
        volume = slider("Laptop volume") { PcState.set("volume", it); volumeText.text = "$it%" }
        val (t, i) = sliderCard(R.drawable.ic_speaker, "Laptop volume", volumeText, volume)
        volumeTile = t
        muteBtn = i
        i.isClickable = true
        i.background = RippleDrawable(ColorStateList.valueOf(P.line), null, rounded(P.ink, 0, 22))
        i.setOnClickListener { PcState.state?.let { PcState.set("mute", if (it.muted) 0 else 1); renderPc() } }
        return t
    }

    private fun brightCard(): View {
        brightText = text("", 14f, P.text2, bold = true)
        bright = slider("Laptop brightness") { PcState.set("brightness", it); brightText.text = "$it%" }
        val (t, i) = sliderCard(R.drawable.ic_sun, "Laptop brightness", brightText, bright)
        brightTile = t
        i.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        return t
    }

    private var wasLinked = false
    private var holding = false

    private fun slider(says: String, onSet: (Int) -> Unit) = DotSlider(this).also {
        it.ink = P.ink; it.off = P.dotOff; it.red = P.red
        it.contentDescription = says
        it.onSet = onSet
        it.onDrag = { v -> holding = v >= 0 }
    }

    private lateinit var statsTile: LinearLayout
    private lateinit var statsRows: LinearLayout
    private val statBars = mutableListOf<Triple<DotBar, TextView, TextView>>()
    private lateinit var statsTop: LinearLayout

    /** How busy the laptop is. It only works it out while this is on screen. */
    private fun stats(): View {
        val t = tile()
        statsTile = t
        t.addView(caption("How it's doing"))
        statsRows = LinearLayout(this)
        statsRows.orientation = LinearLayout.VERTICAL
        for (name in listOf("Processor", "Memory")) {
            val head = LinearLayout(this)
            head.orientation = LinearLayout.HORIZONTAL
            val label = text(name, 15f, P.ink, bold = true)
            head.addView(label, LinearLayout.LayoutParams(0, -2, 1f))
            val v = text("", 14f, P.text2, bold = true)
            head.addView(v)
            statsRows.addView(head, margins(top = 14))
            val bar = DotBar(this)
            bar.ink = P.ink; bar.off = P.dotOff
            statsRows.addView(bar, margins(top = 8))
            statBars.add(Triple(bar, v, label))
        }
        statsTop = LinearLayout(this)
        statsTop.orientation = LinearLayout.VERTICAL
        statsRows.addView(statsTop, margins(top = 10))
        t.addView(statsRows)
        t.visibility = View.GONE
        return t
    }

    private fun renderPc() {
        if (!::statsTile.isInitialized) return
        val s = if (LinkService.linkKind.isEmpty()) null else PcState.state
        renderFocus()
        ((findTile as LinearLayout).getChildAt(1) as TextView).let {
            it.text = if (PcState.ringing) "Stop ringing" else "Find laptop"
            it.setTextColor(if (PcState.ringing) P.red else P.text2)
            findTile.contentDescription = it.text
        }
        for ((v, on) in listOf(volumeTile to (s != null && s.volume >= 0), brightTile to (s != null && s.brightness >= 0), statsTile to (s != null))) {
            val show = if (on) View.VISIBLE else View.GONE
            if (v.visibility != show) {
                v.visibility = show
                if (on && motionOn()) { v.alpha = 0f; v.animate().alpha(1f).setDuration(260).start() }
            }
        }
        fitCells()
        heroBattery.visibility = if (s != null && s.battery >= 0) View.VISIBLE else View.GONE
        if (s == null) return
        if (s.battery >= 0) {
            heroBar.value = s.battery
            heroBar.alarm = if (s.battery <= 15 && !s.charging) P.red else null
            heroPct.text = "${s.battery}%" + if (s.charging) " charging" else ""
            heroBattery.contentDescription = "Laptop battery " + heroPct.text
        }
        volume.isEnabled = s.control
        bright.isEnabled = s.control
        volume.dim = s.muted || !s.control
        bright.dim = !s.control
        muteBtn.alpha = if (s.muted) 0.4f else 1f
        muteBtn.contentDescription = if (s.muted) "Unmute the laptop" else "Mute the laptop"
        if (!holding) {
            volume.value = s.volume
            bright.value = s.brightness
            volumeText.text = if (s.muted) "Muted" else if (s.volume >= 0) "${s.volume}%" else ""
            brightText.text = if (s.brightness >= 0) "${s.brightness}%" else ""
        }
        val vals = listOf(s.cpu to (if (s.cpu >= 0) "${s.cpu}%" else "…"), s.memory to s.memText.ifEmpty { "…" })
        for ((i, b) in statBars.withIndex()) {
            b.first.value = vals[i].first
            b.first.alarm = if (vals[i].first >= 90) P.red else null
            b.second.text = vals[i].second
        }
        statsTop.removeAllViews()
        for ((name, cpu) in s.top) {
            val r = LinearLayout(this)
            r.orientation = LinearLayout.HORIZONTAL
            r.addView(text(name, 13f, P.text2).also { it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END }, LinearLayout.LayoutParams(0, -2, 1f))
            r.addView(text("$cpu%", 13f, P.text2))
            statsTop.addView(r, margins(top = 6))
        }
    }

    /** "Allow this laptop?" — the first time a laptop links over Bluetooth. Nothing is shared until you allow it. */
    private fun approval(): View {
        approvalBox = LinearLayout(this)
        approvalBox.orientation = LinearLayout.VERTICAL
        approvalBox.setPadding(dp(20), dp(18), dp(20), dp(18))
        approvalBox.background = rounded(P.tile, P.red, 26)
        approvalBox.addView(caption("Request", P.red))
        approvalText = text("", 17f, P.ink, bold = true)
        approvalBox.addView(approvalText, margins(top = 8))
        approvalBox.addView(text("It will see your notifications, texts and contacts, and can make calls and texts.", 13f, P.text2), margins(top = 6))
        val ab = LinearLayout(this)
        ab.orientation = LinearLayout.HORIZONTAL
        val deny = button("Deny", primary = false)
        val allow = button("Allow", primary = true)
        deny.setOnClickListener { answerApproval(false) }
        allow.setOnClickListener { answerApproval(true) }
        ab.addView(deny, LinearLayout.LayoutParams(0, dp(48), 1f).also { it.marginEnd = dp(8) })
        ab.addView(allow, LinearLayout.LayoutParams(0, dp(48), 1f))
        approvalBox.addView(ab, margins(top = 14))
        approvalBox.visibility = View.GONE
        return approvalBox
    }

    private fun setup(): View {
        setupTile = tile()
        setupTile.addView(caption("Set up"))
        setupRows = LinearLayout(this)
        setupRows.orientation = LinearLayout.VERTICAL
        setupTile.addView(setupRows, margins(top = 6))
        return setupTile
    }

    /** "Requests to laptop": only there while something you asked for is on its way or just finished. */
    private fun requests(): View {
        requestsTile = tile()
        requestsTile.addView(caption("Requests to laptop"))
        requestsRows = LinearLayout(this)
        requestsRows.orientation = LinearLayout.VERTICAL
        requestsTile.addView(requestsRows, margins(top = 4))
        requestsTile.visibility = View.GONE
        return requestsTile
    }

    private fun renderRequests() {
        Requests.expire()
        val now = System.currentTimeMillis()
        val list = Requests.items.toList()
        val key = list.joinToString("|") { "${it.id}:${it.state}:${it.msg}:${it.cancelUntil > now}" }
        if (key == requestsKey) return
        requestsKey = key
        requestsRows.removeAllViews()
        requestsTile.visibility = if (list.isEmpty()) View.GONE else View.VISIBLE
        for (item in list) {
            val row = LinearLayout(this)
            row.orientation = LinearLayout.HORIZONTAL
            row.gravity = Gravity.CENTER_VERTICAL
            val words = LinearLayout(this)
            words.orientation = LinearLayout.VERTICAL
            words.addView(text(item.label, 15f, P.ink, bold = true))
            val (stateText, color) = when (item.state) {
                Requests.WAITING -> "Waiting for the laptop…" to P.text2
                Requests.DONE -> (item.msg.ifEmpty { "Done" }) to P.ok
                else -> ("Didn't work. " + item.msg).trim() to P.red
            }
            words.addView(text(stateText, 13f, color), margins(top = 2))
            row.addView(words, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            if (item.cancelUntil > now) {
                val cancel = button("Cancel", primary = false, small = true)
                cancel.setOnClickListener {
                    LinkService.instance?.laptopCommand("cancel")
                    item.cancelUntil = 0
                    item.msg = "Cancelling…"
                    renderRequests()
                }
                row.addView(cancel, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(36)).also { it.marginStart = dp(10) })
            }
            requestsRows.addView(row, margins(top = 12))
        }
    }

    private fun controls(): View {
        val t = tile()
        t.addView(caption("Control the laptop"))
        val items = listOf(Triple("Lock", "lock", R.drawable.ic_lock), Triple("Sleep", "sleep", R.drawable.ic_moon),
            Triple("Wake", "wake", R.drawable.ic_sun), Triple("Restart", "restart", R.drawable.ic_restart),
            Triple("Shut down", "shutdown", R.drawable.ic_power), Triple("Find laptop", "find", R.drawable.ic_bell))
        for ((n, line) in items.chunked(3).withIndex()) {
            val r = LinearLayout(this)
            r.orientation = LinearLayout.HORIZONTAL
            for ((label, action, icon) in line) {
                val b = roundTile(label, icon, danger = action == "shutdown")
                b.setOnClickListener { if (action == "find") findLaptop() else onControl(action, label) }
                r.addView(b, LinearLayout.LayoutParams(0, -2, 1f))
                if (action == "wake") wakeTile = b else controlTiles.add(b)
                if (action == "find") findTile = b
            }
            t.addView(r, margins(top = if (n == 0) 14 else 18))
        }
        t.addView(focusRow(), margins(top = 20))
        return t
    }

    /** Focus on the laptop: nothing from this phone pops up there for a while. */
    private fun focusRow(): View {
        val r = LinearLayout(this)
        r.orientation = LinearLayout.HORIZONTAL
        r.gravity = Gravity.CENTER_VERTICAL
        r.background = rounded(P.tile2, 0, 20)
        r.setPadding(dp(16), dp(10), dp(8), dp(10))
        val i = ImageView(this)
        i.setImageResource(R.drawable.ic_focus)
        i.imageTintList = ColorStateList.valueOf(P.ink)
        r.addView(i, LinearLayout.LayoutParams(dp(20), dp(20)).also { it.marginEnd = dp(12) })
        val words = LinearLayout(this)
        words.orientation = LinearLayout.VERTICAL
        focusTitle = text("Focus", 15f, P.ink)
        focusSub = text("", 12f, P.text2)
        focusTitle.maxLines = 1; focusSub.maxLines = 2
        words.addView(focusTitle)
        words.addView(focusSub)
        r.addView(words, LinearLayout.LayoutParams(0, -2, 1f))
        focusChips = LinearLayout(this)
        focusChips.orientation = LinearLayout.HORIZONTAL
        r.addView(focusChips)
        // the row itself opens the dial: any length, or until you end it
        r.isClickable = true
        r.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile2, 0, 20), null)
        r.setOnClickListener { focusSheet() }
        words.contentDescription = "Focus. Opens the timer."
        renderFocus()
        return r
    }

    private fun renderFocus() {
        if (!::focusChips.isInitialized) return
        val f = PcState.focus
        // this runs at every update from the laptop: a button rebuilt under a finger loses its tap,
        // so they're only made anew when they'd be different ones
        val key = if (f.on) "on, by phone: ${f.byPhone}" else "${FocusTimes.first(this)}|${FocusTimes.second(this)}"
        val anew = key != focusKey
        if (anew) { focusKey = key; focusChips.removeAllViews() }
        fun chip(label: String, say: String, run: () -> Unit) {
            val b = button(label, primary = false, small = true)
            b.contentDescription = say
            b.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile, P.line, 18), null)
            b.setOnClickListener { if (LinkService.linkKind.isEmpty()) toast("The laptop isn't linked right now.") else run() }
            focusChips.addView(b, LinearLayout.LayoutParams(-2, dp(36)).also { it.marginStart = dp(6) })
        }
        if (!f.on) {
            focusTitle.text = "Focus"
            focusSub.text = "No pop-ups from this phone on the laptop. Hold a time to change it."
            if (anew) {
                for ((which, m) in listOf(0 to FocusTimes.first(this), 1 to FocusTimes.second(this))) {
                    chip(FocusTimes.short(m), "Focus for " + FocusDial.label(m)) { PcState.setFocus(true, m) }
                    focusChips.getChildAt(focusChips.childCount - 1).setOnLongClickListener { focusSheet(editing = which); true }
                }
                chip("More", "Choose how long") { focusSheet() }
            }
        } else {
            focusTitle.text = when {
                f.byPhone -> "Focus with Do Not Disturb"
                f.until > 0 -> "Focus until " + untilText(f.until)
                else -> "Focus on"
            }
            focusSub.text = (if (f.held == 0) "Nothing has come in yet" else if (f.held == 1) "1 pop-up held back on the laptop" else "${f.held} pop-ups held back on the laptop") +
                (if (f.byPhone) " · ends with Do Not Disturb" else "")
            if (anew && !f.byPhone) chip("End", "End focus") { PcState.setFocus(false) }
        }
        focusTitle.setTextColor(if (f.on) P.red else P.ink)
        renderFocusSettings()
    }

    /** Focus in Settings: start it (with the dial), the Home buttons' lengths, and Do Not Disturb. */
    private fun focusSettings(): View {
        val now = row(R.drawable.ic_focus, "Focus", "No pop-ups from this phone on the laptop") { focusSheet() }
        focusSetNow = valueOf(now, "")
        val times = row(R.drawable.ic_sliders, "Home buttons", "Hold one on Home to change it, too") {
            val sheet = tile()
            sheet.addView(caption("Home buttons"))
            sheet.addView(text("The two Focus lengths on Home. Tap one to change it.", 13f, P.text2), margins(top = 6, bottom = 6))
            for (which in 0..1) {
                if (which > 0) sheet.addView(divider())
                val m = if (which == 0) FocusTimes.first(this) else FocusTimes.second(this)
                sheet.addView(row(R.drawable.ic_focus, "Button ${which + 1}", "") { openSheet?.dismiss(); focusSheet(editing = which) }.also { valueOf(it, FocusDial.label(m)) })
            }
            showSheet(sheet)
        }
        focusSetTimes = valueOf(times, "")
        val dnd = row(R.drawable.ic_moon, "With Do Not Disturb", "The laptop goes quiet while this phone is on it") {
            val f = PcState.focus
            if (LinkService.instance?.send(org.json.JSONObject().put("t", "focus_follow").put("on", !f.follow)) == null || LinkService.linkKind.isEmpty())
                toast("The laptop isn't linked right now: it keeps this setting.")
        }
        focusSetDnd = valueOf(dnd, "")
        renderFocusSettings()
        return group("Focus", listOf(now, times, dnd))
    }

    /** "5:40 PM" today, "Sun 9:00 AM" on another day. */
    private fun untilText(ms: Long): String {
        return if (android.text.format.DateUtils.isToday(ms)) clock(ms)
        else java.text.SimpleDateFormat("EEE", java.util.Locale.getDefault()).format(java.util.Date(ms)) + " " + clock(ms)
    }

    private fun renderFocusSettings() {
        val f = PcState.focus
        focusSetNow?.text = when {
            LinkService.linkKind.isEmpty() -> ""
            !f.on -> "Start"
            f.until > 0 -> "Until " + untilText(f.until)
            else -> "On"
        }
        focusSetTimes?.text = FocusTimes.short(FocusTimes.first(this)) + " · " + FocusTimes.short(FocusTimes.second(this))
        focusSetDnd?.text = if (LinkService.linkKind.isEmpty()) "" else if (f.follow) "On" else "Off"
    }

    /**
     * Focus, with the dial: drag round it for how long (or pick a length), then Start. With
     * [editing] set it changes one of the two Home buttons' lengths instead.
     */
    private fun focusSheet(editing: Int? = null) {
        val f = PcState.focus
        val sheet = tile()
        sheet.addView(caption(if (editing != null) "Home button ${editing + 1}" else "Focus"))
        val sub = text(if (editing != null) "Pick the length this button starts." else
            "For a while, nothing from this phone pops up on the laptop. It all waits there, and one summary says what came in. Calls still ring.", 13f, P.text2)
        sheet.addView(sub, margins(top = 6))

        // on already: say until when, with End
        if (editing == null && f.on) {
            val now = text(when {
                f.byPhone -> "On now, with this phone's Do Not Disturb"
                f.until > 0 -> "On until " + untilText(f.until)
                else -> "On until you end it"
            }, 15f, P.red)
            sheet.addView(now, margins(top = 14))
        }

        val start = if (editing != null) (if (editing == 0) FocusTimes.first(this) else FocusTimes.second(this)) else FocusTimes.first(this)
        val dial = FocusDial(this)
        dial.ink = P.ink; dial.off = P.dotOff; dial.red = P.red
        dial.minutes = start
        val big = DotTextView(this, 4.6f)
        big.color = P.ink
        val unit = text("", 12f, P.text2)
        unit.gravity = Gravity.CENTER
        val ends = text("", 13f, P.text2)
        ends.gravity = Gravity.CENTER
        val centre = LinearLayout(this)
        centre.orientation = LinearLayout.VERTICAL
        centre.gravity = Gravity.CENTER_HORIZONTAL
        centre.addView(big, LinearLayout.LayoutParams(-2, -2))
        centre.addView(unit, margins(top = 10))
        centre.addView(ends, margins(top = 2))
        val face = FrameLayout(this)
        face.addView(dial, FrameLayout.LayoutParams(-2, -2, Gravity.CENTER))
        face.addView(centre, FrameLayout.LayoutParams(-2, -2, Gravity.CENTER))
        sheet.addView(face, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })

        val go = button("", primary = true)
        fun show(m: Int) {
            big.text = FocusDial.big(m)
            unit.text = if (m < 60) "MINUTES" else "HOURS"
            ends.text = if (editing != null) FocusDial.label(m) else "until " + untilText(System.currentTimeMillis() + m * 60_000L)
            go.text = if (editing != null) "Save: " + FocusDial.label(m) else "Focus for " + FocusDial.label(m)
            go.contentDescription = go.text
        }
        dial.onChange = { show(it) }
        show(start)

        // a few lengths in one tap
        val presets = LinearLayout(this)
        presets.orientation = LinearLayout.HORIZONTAL
        presets.gravity = Gravity.CENTER
        for (m in listOf(15, 30, 60, 120, 240, 480, 1440)) {
            val b = button(if (m == 1440) "24 h" else FocusTimes.short(m), primary = false, small = true)
            b.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile, P.line, 18), null)
            b.setOnClickListener { dial.minutes = m; show(m); b.performHapticFeedback(android.view.HapticFeedbackConstants.CONTEXT_CLICK) }
            presets.addView(b, LinearLayout.LayoutParams(-2, dp(36)).also { it.marginStart = dp(3); it.marginEnd = dp(3) })
        }
        val presetScroll = android.widget.HorizontalScrollView(this)
        presetScroll.isHorizontalScrollBarEnabled = false
        presetScroll.addView(presets)
        sheet.addView(presetScroll, LinearLayout.LayoutParams(-2, -2).also { it.topMargin = dp(14); it.gravity = Gravity.CENTER_HORIZONTAL })

        go.setOnClickListener {
            if (editing != null) {
                FocusTimes.set(this, editing, dial.minutes)
                renderFocus()
                openSheet?.dismiss()
                toast("Home button ${editing + 1}: " + FocusDial.label(dial.minutes))
                return@setOnClickListener
            }
            if (!PcState.setFocus(true, dial.minutes)) { toast("The laptop isn't linked right now."); return@setOnClickListener }
            openSheet?.dismiss()
            toast("Focus for " + FocusDial.label(dial.minutes) + ". Nothing from this phone pops up on the laptop.")
        }
        sheet.addView(go, LinearLayout.LayoutParams(-1, dp(52)).also { it.topMargin = dp(16) })
        if (editing == null) {
            val forever = button("Until I end it", primary = false)
            forever.setOnClickListener {
                if (!PcState.setFocus(true, 0)) { toast("The laptop isn't linked right now."); return@setOnClickListener }
                openSheet?.dismiss()
                toast("Focus until you end it.")
            }
            sheet.addView(forever, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(8) })
            if (f.on && !f.byPhone) {
                val end = button("End focus", primary = false)
                end.setTextColor(P.red)
                end.setOnClickListener { PcState.setFocus(false); openSheet?.dismiss() }
                sheet.addView(end, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(8) })
            }
        }
        showSheet(sheet)
    }

    // --------------------------------------------------------------- shortcuts

    private class Shortcut(val id: String, val label: String, val icon: Int, val sub: String, val group: String, val opens: Boolean, val action: () -> Unit)

    private fun open(c: Class<*>) = startActivity(Intent(this, c))

    private val allShortcuts by lazy { listOf(
        Shortcut("remote", "Mousepad", R.drawable.ic_touchpad, "Pointer, keys, media and slides", "Control", true) { open(TouchpadActivity::class.java) },
        Shortcut("pad", "Controller", R.drawable.ic_gamepad, "Play the laptop's games", "Control", true) { open(ControllerActivity::class.java) },
        Shortcut("files", "Send files", R.drawable.ic_send, "To Downloads/Nyx on the laptop", "Share", false) { pickFiles() },
        Shortcut("lock", "Lock", R.drawable.ic_lock, "Locks the laptop", "Control", false) { onControl("lock", "Lock") },
        Shortcut("find", "Find laptop", R.drawable.ic_bell, "It rings out loud, even when muted", "Control", false) { findLaptop() },
        Shortcut("focus", "Laptop focus", R.drawable.ic_focus, "No pop-ups from this phone, for as long as you choose", "Control", false) { focusSheet() },
        Shortcut("clip", "Send clipboard", R.drawable.ic_clip, "What you copied last", "Share", false) { sendClipboard() },
        Shortcut("browse", "Laptop files", R.drawable.ic_folder, "Look in folders you chose there", "Share", true) { open(FilesActivity::class.java) },
        Shortcut("shots", "Screenshots", R.drawable.ic_image, "The laptop's newest ones", "Share", true) { open(ShotsActivity::class.java) },
        Shortcut("webcam", "Webcam", R.drawable.ic_camera, "The laptop uses this camera", "Camera and sound", true) { startWebcam() },
        Shortcut("mic", "Microphone", R.drawable.ic_mic, "The laptop hears through this phone", "Camera and sound", false) { toggleMic() },
        Shortcut("sound", "Sound on laptop", R.drawable.ic_speaker, "Play this phone through its speakers", "Camera and sound", false) { toggleSound() },
        Shortcut("listen", "Laptop sound here", R.drawable.ic_laptop, "This phone as the laptop's speaker", "Camera and sound", false) { laptopSound() },
        Shortcut("show", "Show screen", R.drawable.ic_phone, "Mirror this phone on the laptop", "Screen", true) { open(MirrorStartActivity::class.java) },
        Shortcut("screen", "Second screen", R.drawable.ic_monitor, "More room for the laptop", "Screen", true) { open(ScreenActivity::class.java) },
    ) }

    private fun startWebcam() {
        // before Android asks for the camera: it would be for nothing
        if (LinkService.linkKind.isEmpty()) { toast("The laptop isn't linked right now."); return }
        open(CameraActivity::class.java)
    }

    private fun findLaptop() {
        val stop = PcState.ringing
        if (!PcState.find(!stop)) { toast("The laptop isn't linked right now, so it can't ring."); return }
        toast(if (stop) "Stopped." else "Asking your laptop to ring…")
    }

    /** Everything, in groups. Holding one puts it on Home. */
    private fun toolGroups(): List<View> = listOf("Control", "Share", "Camera and sound", "Screen").map { g ->
        group(g, allShortcuts.filter { it.group == g }.map { s ->
            val r = row(s.icon, s.label, s.sub, chevron = s.opens) { s.action() }
            r.setOnLongClickListener {
                val now = chosenShortcuts()
                toast(when {
                    s.id in now -> s.label + " is already on Home."
                    now.size >= Shortcuts.MAX -> "Home has ${Shortcuts.MAX} already. Remove one there first (Edit)."
                    else -> { saveShortcuts(Shortcuts.add(now, s.id)); s.label + " is on Home now." }
                })
                true
            }
            // a screen reader says what holding it does
            r.accessibilityDelegate = object : View.AccessibilityDelegate() {
                override fun onInitializeAccessibilityNodeInfo(v: View, info: android.view.accessibility.AccessibilityNodeInfo) {
                    super.onInitializeAccessibilityNodeInfo(v, info)
                    info.addAction(android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction(
                        android.view.accessibility.AccessibilityNodeInfo.ACTION_LONG_CLICK, "Put on Home"))
                }
            }
            if (s.id == "mic") micButton = rowTitle(r)
            r
        })
    }

    private lateinit var shortcutRows: LinearLayout

    private fun chosenShortcuts() =
        Shortcuts.parse(getSharedPreferences("ui", MODE_PRIVATE).getString("shortcuts", null), allShortcuts.map { it.id })

    private fun saveShortcuts(ids: List<String>) {
        getSharedPreferences("ui", MODE_PRIVATE).edit().putString("shortcuts", ids.joinToString(",")).apply()
        renderShortcuts()
    }

    /** The things you reach for most. Edit picks which, and their order. */
    private fun shortcuts(): View {
        val t = tile()
        t.setPadding(dp(20), dp(9), dp(20), dp(20)) // the 40 dp header row brings its own space
        val head = LinearLayout(this)
        head.orientation = LinearLayout.HORIZONTAL
        head.gravity = Gravity.CENTER_VERTICAL
        head.addView(caption("Shortcuts"), LinearLayout.LayoutParams(0, -2, 1f))
        val edit = text("Edit", 13f, P.ink, bold = true)
        edit.gravity = Gravity.CENTER_VERTICAL
        edit.setPadding(dp(12), 0, dp(4), 0)
        edit.contentDescription = "Edit shortcuts"
        edit.setOnClickListener { editShortcuts() }
        head.addView(edit, LinearLayout.LayoutParams(-2, dp(40)))
        t.addView(head)
        shortcutRows = LinearLayout(this)
        shortcutRows.orientation = LinearLayout.VERTICAL
        t.addView(shortcutRows)
        renderShortcuts()
        return t
    }

    private fun renderShortcuts() {
        shortcutRows.removeAllViews()
        val items = chosenShortcuts().mapNotNull { id -> allShortcuts.find { it.id == id } }
        if (items.isEmpty()) shortcutRows.addView(text("None yet. Tap Edit to add some.", 14f, P.text2), margins(top = 4))
        val per = if (!wide && homeCards().any { it.id == "shortcuts" && it.half }) 1 else 2
        for (line in items.chunked(per)) {
            val r = LinearLayout(this)
            r.orientation = LinearLayout.HORIZONTAL
            for ((i, s) in line.withIndex())
                r.addView(bigTile(s), LinearLayout.LayoutParams(0, -1, 1f).also { if (i > 0) it.marginStart = dp(10) })
            if (line.size < per) r.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f).also { it.marginStart = dp(10) })
            shortcutRows.addView(r, margins(top = if (shortcutRows.childCount == 0) 6 else 10))
        }
    }

    private fun bigTile(s: Shortcut): View {
        val t = LinearLayout(this)
        t.orientation = LinearLayout.VERTICAL
        t.minimumHeight = dp(92)
        t.setPadding(dp(16), dp(16), dp(12), dp(14))
        t.isClickable = true
        t.isFocusable = true
        t.contentDescription = s.label
        t.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile2, 0, 20), null)
        val i = ImageView(this)
        i.setImageResource(s.icon)
        i.imageTintList = ColorStateList.valueOf(P.ink)
        t.addView(i, LinearLayout.LayoutParams(dp(26), dp(26)))
        t.addView(View(this), LinearLayout.LayoutParams(1, 0, 1f))
        t.addView(text(s.label, 15f, P.ink, bold = true).also { it.maxLines = 2 }, wrap(top = 10))
        t.setOnClickListener { s.action() }
        pressable(t)
        return t
    }

    private fun editShortcuts() {
        val sheet = tile()
        fun mark(sign: String, says: String, on: Boolean, action: () -> Unit): View {
            val v = text(sign, 18f, P.ink, bold = true)
            v.gravity = Gravity.CENTER
            v.contentDescription = says
            v.alpha = if (on) 1f else 0.25f
            v.isEnabled = on
            v.background = RippleDrawable(ColorStateList.valueOf(P.line), null, rounded(P.ink, 0, 20))
            v.setOnClickListener { action() }
            return v
        }
        fun render() {
            sheet.removeAllViews()
            val now = chosenShortcuts()
            fun change(ids: List<String>) { saveShortcuts(ids); render() }
            fun line(s: Shortcut, marks: List<View>) {
                val r = LinearLayout(this)
                r.orientation = LinearLayout.HORIZONTAL
                r.gravity = Gravity.CENTER_VERTICAL
                val i = ImageView(this)
                i.setImageResource(s.icon)
                i.imageTintList = ColorStateList.valueOf(P.ink)
                r.addView(i, LinearLayout.LayoutParams(dp(22), dp(22)))
                r.addView(text(s.label, 15f, P.ink, bold = true), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(16) })
                for (m in marks) r.addView(m, LinearLayout.LayoutParams(dp(44), dp(48)))
                sheet.addView(r, margins())
            }
            sheet.addView(caption("On Home · ${now.size} of ${Shortcuts.MAX}"))
            if (now.isEmpty()) sheet.addView(text("None yet. Add some below.", 14f, P.text2), margins(top = 8))
            for ((n, id) in now.withIndex()) {
                val s = allShortcuts.find { it.id == id } ?: continue
                line(s, listOf(
                    mark("↑", "Move ${s.label} up", n > 0) { change(Shortcuts.move(now, id, -1)) },
                    mark("↓", "Move ${s.label} down", n < now.size - 1) { change(Shortcuts.move(now, id, 1)) },
                    mark("−", "Remove ${s.label}", true) { change(now - id) }))
            }
            val more = allShortcuts.filter { it.id !in now }
            if (more.isNotEmpty()) sheet.addView(caption("Add"), margins(top = 14))
            for (s in more) line(s, listOf(mark("+", "Add ${s.label}", now.size < Shortcuts.MAX) { change(Shortcuts.add(now, s.id)) }))
            val done = button("Done", primary = true)
            done.setOnClickListener { openSheet?.dismiss() }
            sheet.addView(done, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(14) })
        }
        render()
        showSheet(sheet)
    }

    private var openSheet: android.app.Dialog? = null
    private val dialogs = mutableListOf<android.app.Dialog>()

    /** Shows a question that goes away with this screen (turning the phone, say). */
    private fun android.app.AlertDialog.Builder.keep() { dialogs.removeAll { !it.isShowing }; dialogs.add(show()) }

    /** A Nyx sheet from the bottom (it scrolls when the phone is too short for it). */
    private fun showSheet(sheet: View): android.app.Dialog {
        // two quick taps open it twice: only the last one stays, as a sheet below it couldn't be closed by its own buttons
        openSheet?.dismiss()
        val dialog = android.app.Dialog(this)
        dialog.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE)
        val scroll = ScrollView(this)
        scroll.isVerticalScrollBarEnabled = false
        scroll.setPadding(dp(12), 0, dp(12), dp(16))
        scroll.addView(sheet)
        dialog.setContentView(scroll)
        dialog.window?.let { w ->
            w.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(android.graphics.Color.TRANSPARENT))
            w.setGravity(Gravity.BOTTOM)
            w.setLayout(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT)
            w.setWindowAnimations(android.R.style.Animation_InputMethod) // slides up from the bottom
        }
        dialog.show()
        openSheet = dialog
        return dialog
    }

    override fun onDestroy() {
        try { openSheet?.dismiss() } catch (e: Exception) {}
        for (d in dialogs) try { d.dismiss() } catch (e: Exception) {}
        super.onDestroy()
    }

    private fun toggleSound() {
        if (AudioShareService.running) AudioShareService.instance?.finish(tell = true)
        else startActivity(Intent(this, AudioStartActivity::class.java))
    }

    /** The laptop's sound on this phone: starts it, or shows what plays where, with Stop. */
    private fun laptopSound() {
        if (LaptopSpeaker.on && LaptopSpeaker.listening) { laptopSoundSheet(); return }
        if (LinkService.linkKind.isEmpty()) { toast("The laptop isn't linked right now."); return }
        if (LinkService.linkKind == "Bluetooth") { toast("This needs Wi-Fi: Bluetooth is too slow for it."); return }
        LaptopSpeaker.listen(this, true)
        laptopSoundSheet()
    }

    private fun handleLaptopSound(i: Intent?) {
        if (i?.getBooleanExtra(LaptopSpeaker.OPEN, false) != true) return
        i.removeExtra(LaptopSpeaker.OPEN)
        if (LaptopSpeaker.on) laptopSoundSheet()
    }

    private fun laptopSoundSheet() {
        val sheet = tile()
        sheet.addView(caption("Laptop sound here"))
        val sub = text("", 13f, P.text2)
        sheet.addView(sub, margins(top = 6))
        val list = LinearLayout(this)
        list.orientation = LinearLayout.VERTICAL
        sheet.addView(list, margins(top = 8))
        val stop = button("Stop", primary = false)
        stop.setOnClickListener { LaptopSpeaker.listen(this, false); openSheet?.dismiss() }
        sheet.addView(stop, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(12) })
        val dialog = showSheet(sheet)
        val show = {
            val s = LaptopSpeaker.state
            if (!LaptopSpeaker.on) dialog.dismiss()
            else {
                sub.text = when {
                    s == null -> "Starting on the laptop…"
                    !s.split -> "This laptop's Windows can't tell programs apart, so everything plays on both."
                    s.apps.isEmpty() -> "What you play on the laptop is heard here now. Each program shows up below, to keep it there instead."
                    else -> "Tap a program to change where it plays. Calls stay on the laptop, with its microphone."
                }
                list.removeAllViews()
                for (app in s?.apps ?: emptyList()) valueOf(row(R.drawable.ic_speaker, app.name, app.where) { LaptopSpeaker.choose(app, app.next) }.also { list.addView(it) }, app.choice)
            }
        }
        dialog.setOnDismissListener { LaptopSpeaker.watchers.remove(show) }
        LaptopSpeaker.watchers.add(show)
        show()
    }

    private fun looks(): View {
        val now = Looks.get(this)
        val r = row(if (P.dark) R.drawable.ic_moon else R.drawable.ic_sun, "Light or dark", "Or the same as your phone") { setLooks(Looks.next(now)) }
        valueOf(r, Looks.label(now))
        return group("Appearance", listOf(r))
    }

    private fun music(): View {
        lateinit var here: TextView
        lateinit var there: TextView
        fun label(on: Boolean) = if (on) "On" else "Off"
        val a = row(R.drawable.ic_music, "Laptop music here", "See and control it from this phone") {
            val on = !Music.laptopHere(this)
            Music.setLaptopHere(this, on)
            here.text = label(on)
            if (on) LinkService.instance?.send(org.json.JSONObject().put("t", "get_pc_media"))
            else LaptopMedia.clear(applicationContext)
        }
        here = valueOf(a, label(Music.laptopHere(this)))
        val b = row(R.drawable.ic_phone, "Phone music on laptop", "The laptop sees and controls it") {
            val on = !Music.phoneThere(this)
            Music.setPhoneThere(this, on)
            there.text = label(on)
            MediaWatch.resend()
        }
        there = valueOf(b, label(Music.phoneThere(this)))
        lateinit var yt: TextView
        val d = row(R.drawable.ic_image, "YouTube pictures", "Looked up on youtube.com by title and channel") {
            val on = !Music.ytCovers(this)
            Music.setYtCovers(this, on)
            yt.text = label(on)
            MediaWatch.resend()
        }
        yt = valueOf(d, label(Music.ytCovers(this)))
        return group("Music controls", listOf(a, b, d))
    }

    // ----------------------------------------------------------------- live updates

    private var liveRefresh: (() -> Unit)? = null

    /** Live updates in Settings: on or off, which kinds, their look, and Android's own switch. */
    private fun liveSettings(): View {
        lateinit var onV: TextView
        lateinit var whatV: TextView
        lateinit var lookV: TextView
        fun what() = Live.KINDS.count { Live.kindOn(this, it) }.let { if (it == Live.KINDS.size) "All" else if (it == 0) "None" else "$it of ${Live.KINDS.size}" }
        val a = row(R.drawable.ic_bell, "Live updates",
            if (Live.chips) "A chip at the top of the screen while something's going on" else "Kept in your notifications while something's going on") {
            Live.setOn(this, !Live.on(this))
            liveRefresh?.invoke()
        }
        onV = valueOf(a, "")
        val b = row(R.drawable.ic_sliders, "What shows", "Files, the laptop's timer, Find my phone, sharing") { liveWhatSheet { liveRefresh?.invoke() } }
        whatV = valueOf(b, "")
        val d = row(R.drawable.ic_looks, "Look", "Colour, the chip's words and the progress bar") { liveLookSheet { liveRefresh?.invoke() } }
        lookV = valueOf(d, "")
        val e = row(R.drawable.ic_lock, "Android has them off", "Tap to let Nyx show live updates") {
            try { startActivity(Live.systemSettings(this)) } catch (x: Exception) { toast("Open Settings, Notifications, Live updates.") }
        }
        valueOf(e, "Allow").setTextColor(P.red)
        val eLine = divider()
        liveRefresh = {
            val on = Live.on(this)
            onV.text = if (on) "On" else "Off"
            whatV.text = what()
            lookV.text = Live.colourName(this)
            b.alpha = if (on) 1f else 0.38f
            d.alpha = if (on) 1f else 0.38f
            val blocked = on && Live.systemAllows(this) == false
            e.visibility = if (blocked) View.VISIBLE else View.GONE
            eLine.visibility = e.visibility
        }
        val g = group("Live updates", listOf(a, b, d))
        g.addView(eLine)
        g.addView(e, margins())
        liveRefresh?.invoke()
        return g
    }

    private fun liveWhatSheet(changed: () -> Unit) {
        val sheet = tile()
        sheet.addView(caption("What shows"))
        sheet.addView(text("Each is a live update while it's going on, and goes when it's done.", 13f, P.text2), margins(top = 6, bottom = 6))
        val icons = mapOf(Live.FILES to R.drawable.ic_file, Live.TIMER to R.drawable.ic_focus, Live.RING to R.drawable.ic_bell, Live.SHARE to R.drawable.ic_monitor)
        for ((i, k) in Live.KINDS.withIndex()) {
            if (i > 0) sheet.addView(divider())
            lateinit var v: TextView
            val r = row(icons[k] ?: R.drawable.ic_bell, Live.label(k), Live.about(k)) {
                Live.setKind(this, k, !Live.kindOn(this, k))
                v.text = if (Live.kindOn(this, k)) "On" else "Off"
                changed()
            }
            v = valueOf(r, if (Live.kindOn(this, k)) "On" else "Off")
            sheet.addView(r)
        }
        val done = button("Done", primary = true)
        done.setOnClickListener { openSheet?.dismiss() }
        sheet.addView(done, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(14) })
        showSheet(sheet)
    }

    private fun liveLookSheet(changed: () -> Unit) {
        val sheet = tile()
        sheet.addView(caption("Look"))
        val preview = LivePreview(this).also {
            it.accent = Live.colour(this); it.words = Live.words(this); it.dots = Live.dots(this)
            it.screen = if (P.dark) Color.parseColor("#0A0A0A") else Color.parseColor("#E9E9E9")
            it.card = P.tile2; it.ink = P.ink; it.ink2 = P.text2; it.off = P.dotOff
            it.chip = if (P.dark) Color.parseColor("#2A2A2A") else Color.parseColor("#D9D9DE")
        }
        sheet.addView(preview, margins(top = 12))

        sheet.addView(caption("Colour"), margins(top = 18))
        sheet.addView(text("For the card's icon and progress. Android draws the chip itself, in grey.", 13f, P.text2), margins(top = 4))
        val swatches = LinearLayout(this)
        swatches.orientation = LinearLayout.HORIZONTAL
        fun drawSwatches() {
            swatches.removeAllViews()
            for ((name, c) in Live.COLOURS) {
                val chosen = c == Live.colour(this)
                val s = View(this)
                s.background = GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(c)
                    setStroke(dp(if (chosen) 3 else 1), if (chosen) P.ink else P.line)
                }
                s.contentDescription = name + if (chosen) ", chosen" else ""
                s.isClickable = true
                s.isFocusable = true
                s.setOnClickListener {
                    Live.setColour(this, c)
                    preview.accent = c
                    drawSwatches()
                    changed()
                }
                pressable(s)
                swatches.addView(s, LinearLayout.LayoutParams(dp(34), dp(34)).also { it.marginEnd = dp(12) })
            }
        }
        drawSwatches()
        sheet.addView(swatches, margins(top = 10))

        fun choice(title: String, options: List<String>, chosen: () -> Int, pick: (Int) -> Unit) {
            sheet.addView(caption(title), margins(top = 18))
            val bar = LinearLayout(this)
            bar.orientation = LinearLayout.HORIZONTAL
            bar.background = rounded(P.tile2, P.line, 22)
            bar.setPadding(dp(4), dp(4), dp(4), dp(4))
            fun draw() {
                for (i in 0 until bar.childCount) {
                    val t = bar.getChildAt(i) as TextView
                    val on = i == chosen()
                    t.setTextColor(if (on) P.onInk else P.ink)
                    t.background = if (on) rounded(P.ink, 0, 18) else null
                    t.contentDescription = options[i] + if (on) ", chosen" else ""
                }
            }
            for ((i, o) in options.withIndex()) {
                val t = text(o, 14f, P.ink, bold = true)
                t.gravity = Gravity.CENTER
                t.isClickable = true
                t.isFocusable = true
                t.setOnClickListener { pick(i); draw(); changed() }
                bar.addView(t, LinearLayout.LayoutParams(0, dp(38), 1f))
            }
            draw()
            sheet.addView(bar, margins(top = 10))
        }
        choice("In the chip", listOf("A few words", "Just the icon"), { if (Live.words(this)) 0 else 1 }) {
            Live.setWords(this, it == 0); preview.words = it == 0
        }
        choice("Progress", listOf("Dots", "Line"), { if (Live.dots(this)) 0 else 1 }) {
            Live.setDots(this, it == 0); preview.dots = it == 0
        }
        if (!Live.chips) sheet.addView(text("This phone has Android ${Build.VERSION.RELEASE}: they show in your notifications, in your colour. The chip at the top comes with Android 16.", 13f, P.text2), margins(top = 14))

        val buttons = LinearLayout(this)
        buttons.orientation = LinearLayout.HORIZONTAL
        val tryIt = button("Try it", primary = false)
        tryIt.setOnClickListener {
            if (!Live.canShow(this)) {
                toast("Notifications from Nyx are off. Turn them on to see it.")
                try { startActivity(Live.systemSettings(this)) } catch (x: Exception) {}
            } else {
                Live.tryIt(this)
                toast(if (Live.chips) "Look at the top of your screen." else "Look in your notifications.")
            }
        }
        val done = button("Done", primary = true)
        done.setOnClickListener { openSheet?.dismiss() }
        buttons.addView(tryIt, LinearLayout.LayoutParams(0, dp(48), 1f).also { it.marginEnd = dp(10) })
        buttons.addView(done, LinearLayout.LayoutParams(0, dp(48), 1f))
        sheet.addView(buttons, margins(top = 18))
        showSheet(sheet)
    }

    private fun sendClipboard() = toast(ClipShare.say(ClipShare.sendCurrent(this, onlyIfNew = false)))

    /** Ways to reach Nyx without opening it. These only add buttons; the features themselves are on Home and in Tools. */
    private fun quick(): View = group("Use without opening Nyx", listOf(
        row(R.drawable.ic_home, "Home screen widget", "Lock, sleep, Mousepad and music") { addWidget() }.also { valueOf(it, "Add") },
        row(R.drawable.ic_grid, "Quick settings buttons", "Lock, Mousepad, Find laptop, Focus, clipboard") { tilesSheet() }.also { valueOf(it, "Add") }))

    private fun tilesSheet() {
        val sheet = tile()
        sheet.addView(caption("Add to quick settings"))
        sheet.addView(text("Each puts a button where you swipe down for Wi-Fi and Bluetooth. You don't need them: everything here is on Home or in Tools too.", 13f, P.text2), margins(top = 8, bottom = 6))
        for ((i, x) in listOf(Triple("Lock laptop", R.drawable.ic_lock, LockTile::class.java), Triple("Mousepad", R.drawable.ic_touchpad, PadTile::class.java),
            Triple("Find laptop", R.drawable.ic_bell, FindTile::class.java), Triple("Laptop focus", R.drawable.ic_focus, FocusTile::class.java),
            Triple("Send clipboard", R.drawable.ic_clip, ClipTile::class.java)).withIndex()) {
            if (i > 0) sheet.addView(divider())
            sheet.addView(row(x.second, x.first, "") { addTile(x.third, x.first, if (x.third == ClipTile::class.java) R.drawable.ic_stat_nyx else x.second) }.also { valueOf(it, "Add") })
        }
        val done = button("Done", primary = true)
        done.setOnClickListener { openSheet?.dismiss() }
        sheet.addView(done, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(14) })
        showSheet(sheet)
    }

    private lateinit var pairState: TextView

    private fun pairing(): View {
        val p = row(R.drawable.ic_laptop, "Pair another laptop", "Lets one ask for two minutes") { openPairing() }
        pairState = valueOf(p, "")
        return group("Laptops and access", listOf(p,
            row(R.drawable.ic_check, "What Nyx may use", "Permissions, one by one", chevron = true) { open(SetupActivity::class.java) },
            row(R.drawable.ic_power, "Unpair laptops", "If one is lost or sold, it can't link again") { unpairSheet() }))
    }

    /** A lost or stolen laptop keeps its pairing secret: this is how the phone takes it back. */
    private fun unpairSheet() {
        val n = Pairing.count(this)
        val sheet = tile()
        sheet.addView(caption("Unpair laptops"))
        sheet.addView(text(
            if (n == 0) "No laptop is paired with this phone."
            else (if (n == 1) "1 laptop is" else "$n laptops are") + " paired with this phone. Unpairing ends the link now, and each laptop has to pair again (with the code on both screens) before it can see anything here.",
            13f, P.text2), margins(top = 8, bottom = 6))
        if (n > 0) {
            val go = button("Unpair all", primary = true)
            go.setOnClickListener {
                Pairing.forgetAll(this)
                CallWire.sendHome()
                LinkService.instance?.dropLink()
                openSheet?.dismiss()
                toast("Unpaired. A laptop has to pair again to link.")
                renderLaptop()
            }
            sheet.addView(go, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(14) })
        }
        val cancel = button(if (n > 0) "Cancel" else "Done", primary = false)
        cancel.setOnClickListener { openSheet?.dismiss() }
        sheet.addView(cancel, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(8) })
        showSheet(sheet)
    }

    private fun openPairing() {
        if (!bridgeRunning()) toggleBridge()
        if (!bridgeRunning() && !BridgeRestart.wanted(this)) return
        LinkService.instance?.forgiveDenied()
        Announce.openPairing()
        toast("Ready for two minutes. On the laptop, open Nyx and press Pair next to this phone.")
        renderLaptop()
    }

    private fun addWidget() {
        val mgr = android.appwidget.AppWidgetManager.getInstance(this)
        val ok = try { mgr.isRequestPinAppWidgetSupported && mgr.requestPinAppWidget(android.content.ComponentName(this, NyxWidget::class.java), null, null) } catch (e: Exception) { false }
        if (!ok) toast("Hold an empty spot on your home screen, tap Widgets, and pick Nyx.")
    }

    private fun sharing(): View {
        val auto = row(R.drawable.ic_clip, "Auto clipboard", "Copies go to the laptop by themselves") { toggleAutoClip() }
        autoClipButton = valueOf(auto, autoClipLabel())
        val photos = row(R.drawable.ic_image, "Photos on laptop", "Your albums, as small previews") { togglePhotos() }
        photosButton = valueOf(photos, photosLabel())
        val calls = row(R.drawable.ic_phone, "Calls on laptop", "Talk through its mic and speakers") { callSheet() }
        callsButton = valueOf(calls, CallSound.label(CallSound.state(CallSound.wanted, CallSound.look(this))))
        val t = group("Sharing", listOf(
            calls,
            photos,
            auto
        ))
        // taps from the laptop need Android's accessibility switch, which only you can turn on
        controlButton = button("Allow laptop control", primary = false, small = true)
        controlButton.setOnClickListener { allowControl() }
        t.addView(controlButton, LinearLayout.LayoutParams(-1, dp(44)).also { it.topMargin = dp(10) })
        return t
    }

    private fun renderCalls() {
        callsButton?.text = CallSound.label(CallSound.state(CallSound.wanted, CallSound.look(this)))
    }

    /** Calls on the laptop: what's missing, if anything, and the button that fixes it. */
    private fun callSheet() {
        val s = CallSound.state(CallSound.wanted, CallSound.look(this))
        val debugging = android.provider.Settings.Global.getInt(contentResolver, android.provider.Settings.Global.ADB_ENABLED, 0) == 1
        val sheet = tile()
        sheet.addView(caption("Calls on laptop"))
        sheet.addView(text(CallSound.words(s, CallSound.laptop, LinkService.linkKind.isNotEmpty(), debugging), 15f, P.ink), margins(top = 10))
        val (label, act) = when (s) {
            CallSound.State.OFF -> "Turn it on" to {
                LinkService.instance?.send(org.json.JSONObject().put("t", "call_sound_on"))
                toast("Now on the laptop: Nyx shows its Calls page. Press Turn on there.")
            }
            CallSound.State.PLUG_IN -> (if (debugging) "" else "Open settings") to {
                try { startActivity(Intent(android.provider.Settings.ACTION_DEVICE_INFO_SETTINGS)) } catch (e: Exception) { toast("Open Android's settings, then About phone.") }
            }
            CallSound.State.NOT_ALLOWED -> "Allow" to { open(SetupActivity::class.java) }
            CallSound.State.BLUETOOTH_OFF, CallSound.State.NOT_PAIRED, CallSound.State.NOT_CONNECTED -> "Bluetooth settings" to { bluetoothSettings() }
            else -> "" to {}
        }
        if (label.isNotEmpty()) {
            val go = button(label, primary = true)
            go.setOnClickListener { openSheet?.dismiss(); act() }
            sheet.addView(go, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(18) })
        }
        val close = button("Close", primary = false)
        close.setOnClickListener { openSheet?.dismiss() }
        sheet.addView(close, LinearLayout.LayoutParams(-1, dp(48)).also { it.topMargin = dp(if (label.isEmpty()) 18 else 8) })
        showSheet(sheet)
    }

    private fun bluetoothSettings() {
        try { startActivity(Intent(android.provider.Settings.ACTION_BLUETOOTH_SETTINGS)) } catch (e: Exception) { toast("Open Settings, then Bluetooth.") }
    }

    /** The picture the laptop shows on its phone card, with the two ways to set it. */
    private fun picture(): View {
        val t = tile()
        val row = LinearLayout(this)
        row.orientation = LinearLayout.HORIZONTAL
        row.gravity = Gravity.CENTER_VERTICAL

        val frame = FrameLayout(this)
        frame.background = rounded(P.tile2, P.line, 14)
        frame.setPadding(dp(3), dp(3), dp(3), dp(3))
        wallThumb = ImageView(this)
        wallThumb.scaleType = ImageView.ScaleType.CENTER_CROP
        wallThumb.outlineProvider = object : ViewOutlineProvider() {
            override fun getOutline(v: View, o: Outline) = o.setRoundRect(0, 0, v.width, v.height, dpf(11f))
        }
        wallThumb.clipToOutline = true
        frame.addView(wallThumb, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        row.addView(frame, LinearLayout.LayoutParams(dp(62), dp(128)))

        val right = LinearLayout(this)
        right.orientation = LinearLayout.VERTICAL
        right.addView(caption("On your laptop"))
        pictureText = text("", 14f, P.ink)
        right.addView(pictureText, margins(top = 6))
        val btns = LinearLayout(this)
        btns.orientation = LinearLayout.HORIZONTAL
        realWallpaper = button("Use wallpaper", primary = true, small = true)
        realWallpaper.setOnClickListener { askWallpaperAccess() }
        btns.addView(realWallpaper, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(38)).also { it.marginEnd = dp(8) })
        val choose = button("Choose picture", primary = false, small = true)
        choose.setOnClickListener { pickPicture() }
        btns.addView(choose, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(38)))
        right.addView(btns, margins(top = 12))
        backToWall = button("Back to wallpaper", primary = false, small = true)
        backToWall.setOnClickListener {
            Wallpaper.clear(this)
            renderApproval()
            loadThumb()
            LinkService.instance?.sendWallpaper()
            if (!Wallpaper.canReadWallpaper()) toast("Your picture is gone. The laptop shows your wallpaper's colour; Use wallpaper shows the real one.")
        }
        right.addView(backToWall, LinearLayout.LayoutParams(-2, dp(38)).also { it.topMargin = dp(8) })
        row.addView(right, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(18) })

        t.addView(row)
        return t
    }

    private fun log(): View {
        val t = tile()
        t.setPadding(dp(20), dp(9), dp(20), dp(20)) // the 40 dp header row brings its own space
        val head = LinearLayout(this)
        head.orientation = LinearLayout.HORIZONTAL
        head.gravity = Gravity.CENTER_VERTICAL
        head.minimumHeight = dp(40)
        head.addView(caption("Laptop on and off"), LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        // Today | 7 days: a small segmented switch
        val seg = LinearLayout(this)
        seg.orientation = LinearLayout.HORIZONTAL
        seg.setPadding(dp(3), dp(3), dp(3), dp(3))
        seg.background = rounded(P.tile2, 0, 18)
        fun segItem(label: String, days: Int): TextView {
            val t = text(label, 12f, P.ink, bold = true)
            t.gravity = Gravity.CENTER
            t.setPadding(dp(12), 0, dp(12), 0)
            t.setOnClickListener { logDays = days; lastLogKey = ""; paintSeg(); renderLaptop() }
            return t
        }
        segToday = segItem("Today", 1)
        segWeek = segItem("7 days", 7)
        seg.addView(segToday, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(30)))
        seg.addView(segWeek, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(30)))
        paintSeg()
        head.addView(seg, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).also { it.marginEnd = dp(8) })
        val refresh = ImageView(this)
        refresh.setImageResource(R.drawable.ic_refresh)
        refresh.imageTintList = ColorStateList.valueOf(P.ink)
        refresh.setPadding(dp(9), dp(9), dp(9), dp(9))
        refresh.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile2, 0, 18), null)
        refresh.contentDescription = "Refresh the log"
        refresh.setOnClickListener {
            refresh.animate().rotationBy(360f).setDuration(600).start()
            if (LinkService.instance?.requestPowerLog() != true) toast("The laptop isn't linked right now, so this is the last saved log.")
        }
        logTools = listOf(seg, refresh)
        head.addView(refresh, LinearLayout.LayoutParams(dp(36), dp(36)))
        logMore = text("Show all", 13f, P.ink, bold = true)
        logMore.gravity = Gravity.CENTER_VERTICAL
        logMore.setPadding(dp(12), 0, dp(4), 0)
        logMore.setOnClickListener {
            logOpen = !logOpen
            if (!logOpen) { logDays = 1; paintSeg() }
            logMore.text = if (logOpen) "Less" else "Show all"
            lastLogKey = ""
            renderLaptop()
        }
        head.addView(logMore, LinearLayout.LayoutParams(-2, dp(40)))
        t.addView(head)
        logList = LinearLayout(this)
        logList.orientation = LinearLayout.VERTICAL
        t.addView(logList, margins(top = 8))
        return t
    }

    private var logDays = 1
    private var logOpen = false
    private lateinit var logMore: TextView
    private lateinit var logTools: List<View>
    private var lastLogKey = ""
    private lateinit var segToday: TextView
    private lateinit var segWeek: TextView

    private fun paintSeg() {
        for ((v, on) in listOf(segToday to (logDays == 1), segWeek to (logDays == 7))) {
            v.background = if (on) rounded(P.ink, 0, 15) else null
            v.setTextColor(if (on) P.onInk else P.text2)
        }
    }

    private fun startOfToday(): Long {
        val c = java.util.Calendar.getInstance()
        c.set(java.util.Calendar.HOUR_OF_DAY, 0); c.set(java.util.Calendar.MINUTE, 0)
        c.set(java.util.Calendar.SECOND, 0); c.set(java.util.Calendar.MILLISECOND, 0)
        return c.timeInMillis
    }

    // ---------------------------------------------------------------- render

    private fun renderApproval() {
        if (!::approvalBox.isInitialized) return
        val p = LinkService.instance?.pending
        val show = p != null
        if (show && approvalBox.visibility != View.VISIBLE) {
            showTab(0) // it needs an answer, wherever you are
            pages[0].smoothScrollTo(0, 0)
            approvalBox.visibility = View.VISIBLE
            approvalBox.alpha = 0f
            approvalBox.scaleX = 0.97f; approvalBox.scaleY = 0.97f
            approvalBox.animate().alpha(1f).scaleX(1f).scaleY(1f).setDuration(260).start()
        } else if (!show) approvalBox.visibility = View.GONE
        if (p != null) approvalText.text =
            if (p.code.isNotEmpty()) "Pair with ${p.name}?\nCode ${p.code.take(3)} ${p.code.drop(3)}: allow only if the laptop shows the same code."
            else "Allow ${p.name} to link with Nyx?"
        pictureText.text = when {
            Wallpaper.hasCustom(this) -> "Your chosen picture."
            Wallpaper.canReadWallpaper() -> "Your wallpaper. It follows when you change it."
            else -> "Only your wallpaper's colour for now. Tap Use wallpaper to show the real one."
        }
        backToWall.visibility = if (Wallpaper.hasCustom(this)) View.VISIBLE else View.GONE
        realWallpaper.visibility = if (Wallpaper.canReadWallpaper() || Build.VERSION.SDK_INT < 30) View.GONE else View.VISIBLE
    }

    /** Shows the same picture the laptop gets, decoded off the main thread. */
    private fun loadThumb() {
        Thread {
            val bmp: Bitmap? = try {
                Wallpaper.picture(this)?.let { src ->
                    val h = 360
                    Bitmap.createScaledBitmap(src, (src.width * h / src.height.toFloat()).toInt().coerceAtLeast(1), h, true)
                }
            } catch (e: Exception) { null }
            val color = Wallpaper.mainColor(this)
            runOnUiThread {
                if (bmp != null) {
                    wallThumb.setImageBitmap(bmp)
                    wallThumb.alpha = 0f
                    wallThumb.animate().alpha(1f).setDuration(320).start()
                } else {
                    wallThumb.setImageDrawable(null)
                    wallThumb.setBackgroundColor(color?.let { Color.parseColor(it) } ?: P.tile2)
                }
            }
        }.start()
    }

    /** "5:40 PM" or "17:40": whichever the phone is set to. */
    private fun clock(ms: Long): String = android.text.format.DateFormat.getTimeFormat(this).format(java.util.Date(ms))

    /** "Sun 14 Dec, 5:40 PM" */
    private fun dayAndClock(ms: Long, day: String = "EEE d MMM"): String =
        java.text.SimpleDateFormat(day, java.util.Locale.getDefault()).format(java.util.Date(ms)) + ", " + clock(ms)

    private fun renderLaptop() {
        if (!::heroName.isInitialized) return
        val cur = Pairing.current(this)
        val linked = LinkService.linkKind
        val running = bridgeRunning()
        val name = cur?.second?.optString("name")?.takeIf { it.isNotEmpty() } ?: if (cur == null) "No laptop" else "Laptop"
        heroWord.text = name.take(18)
        val pairLeft = Announce.pairingLeft()
        heroName.text = when {
            linked.isNotEmpty() -> "Linked"
            !running -> "Off"
            pairLeft > 0 || cur == null -> "Ready to pair"
            else -> "Waiting"
        }
        if (linked.isNotEmpty() && !wasLinked && motionOn()) heroWord.sweep()
        wasLinked = linked.isNotEmpty()
        heroWord.color = if (linked.isNotEmpty() || cur == null) P.ink else P.text2
        heroDetail.text = when {
            linked.isNotEmpty() -> when (linked) { "Wi-Fi" -> "Over Wi-Fi, encrypted"; "USB" -> "Over the USB cable, encrypted"; else -> "Over Bluetooth" }
            // what's wrong, when something is
            running && (LinkService.status.startsWith("error") || LinkService.status == "Bluetooth is off") && cur != null ->
                LinkService.status.replaceFirstChar { it.uppercase() } + ". Wi-Fi and USB still link by themselves."
            !running -> "Turn the bridge on so your laptop can reach this phone."
            pairLeft > 0 -> "For ${pairLeft / 1000 + 1} more seconds. On the laptop, press Pair next to \"${LinkService.deviceName(this)}\" and check both show the same code."
            // first time: the next step happens on the laptop, so say exactly what to do there
            cur == null -> "Now go to your laptop. Open Nyx there (no Nyx yet? get it at harshit269.github.io/Nyx) and press Pair next to \"${LinkService.deviceName(this)}\". Keep both on the same Wi-Fi."
            else -> cur.second.optLong("last_seen", 0).let {
                if (it > 0) "Last seen " + dayAndClock(it) + ". Links by itself on the same Wi-Fi or your hotspot."
                else "Links by itself when both are on the same Wi-Fi."
            }
        }
        // nothing to control: the one thing left to do is bigger than anything else
        val go: Pair<String, () -> Unit>? = when {
            linked.isNotEmpty() -> null
            !running -> "Turn on" to { toggleBridge(); renderLaptop() }
            cur == null && pairLeft == 0L -> "Pair a laptop" to { openPairing() }
            cur != null -> "Wake laptop" to { wake() }
            else -> null
        }
        heroGo.visibility = if (go == null) View.GONE else View.VISIBLE
        if (go != null) { heroGo.text = go.first; heroGo.setOnClickListener { go.second() } }
        pairState.text = if (pairLeft > 0) "${pairLeft / 1000 + 1} s" else ""
        if (linked.isEmpty()) renderPc()
        headPill.text = when {
            linked.isNotEmpty() -> linked.uppercase()
            running -> "WAITING"
            else -> "OFF"
        }
        headDot.color = when {
            linked.isNotEmpty() -> P.ok
            running -> P.red
            else -> P.text2
        }
        headDot.pulsing = running && linked.isEmpty()

        val canControl = linked.isNotEmpty() && cur?.second?.optBoolean("control", true) != false
        for (b in controlTiles) b.alpha = if (canControl) 1f else 0.38f
        wakeTile.alpha = if (cur != null) 1f else 0.38f
        if (::focusChips.isInitialized) (focusChips.parent as? View)?.alpha = if (linked.isNotEmpty()) 1f else 0.38f
        renderFocusSettings()

        val log = cur?.second?.optJSONArray("power_log")
        // half of Home has no room for the switch and refresh beside "Less", nor for a time beside its words
        val narrow = !wide && HomeCards.rows(homeCards()).any { r -> r.size > 1 && r.any { it.id == "log" } }
        // this runs every second: only rebuild the list when it would look different
        val key = "$logDays|$narrow|${startOfToday()}|${cur == null}|${android.text.format.DateFormat.is24HourFormat(this)}|${log?.toString()?.hashCode()}"
        if (key == lastLogKey) return
        lastLogKey = key
        logList.removeAllViews()
        for (v in logTools) v.visibility = if (logOpen && !narrow) View.VISIBLE else View.GONE
        logMore.visibility = if (log == null || log.length() == 0) View.GONE else View.VISIBLE
        if (log == null || log.length() == 0) {
            logList.addView(text(
                if (cur == null) "Pair with your laptop and its on, off, sleep and wake times show up here."
                else "No log yet. It loads the next time the laptop links.", 14f, P.text2), margins(top = 4, bottom = 4))
            return
        }
        fun labelOf(kind: String) = when (kind) {
            "on" -> "Turned on" to false
            "off" -> "Shut down" to false
            "sleep" -> "Went to sleep" to false
            "wake" -> "Woke up" to false
            else -> "Lost power or froze" to true
        }
        val today = startOfToday()
        val since = today - (logDays - 1) * 24L * 3600 * 1000
        val items = (0 until log.length()).map { log.getJSONObject(it) }.filter { it.optLong("time") >= since }
        if (items.isEmpty()) {
            val last = log.getJSONObject(0)
            val (label, _) = labelOf(last.optString("kind"))
            logList.addView(text(
                (if (logDays == 1) "Nothing yet today." else "Nothing in the last 7 days.") +
                    " Last: " + label.lowercase() + ", " + dayAndClock(last.optLong("time")) + ".",
                14f, P.text2), margins(top = 4, bottom = 4))
            return
        }
        val n = minOf(items.size, if (!logOpen) 3 else if (logDays == 1) 12 else 30)
        for (i in 0 until n) {
            val item = items[i]
            val (label, red) = labelOf(item.optString("kind"))
            val time = item.optLong("time")
            logList.addView(logRow(label, if (time >= today) clock(time) else dayAndClock(time), red, first = i == 0, last = i == n - 1, narrow))
        }
    }

    /** One timeline entry: a dot on a thin rail, what happened, and when. */
    private fun logRow(label: String, time: String, red: Boolean, first: Boolean, last: Boolean, narrow: Boolean): View {
        val row = LinearLayout(this)
        row.orientation = LinearLayout.HORIZONTAL
        row.gravity = Gravity.CENTER_VERTICAL
        val rail = object : View(this) {
            val paint = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG)
            override fun onDraw(c: android.graphics.Canvas) {
                val cx = width / 2f
                val cy = height / 2f
                paint.color = P.line
                paint.strokeWidth = dpf(1.5f)
                if (!first) c.drawLine(cx, 0f, cx, cy, paint)
                if (!last) c.drawLine(cx, cy, cx, height.toFloat(), paint)
                paint.color = if (red) P.red else if (first) P.ink else P.text2
                c.drawCircle(cx, cy, dpf(if (first) 5f else 4f), paint)
            }
        }
        row.addView(rail, LinearLayout.LayoutParams(dp(18), dp(46)))
        val words = LinearLayout(this)
        words.orientation = LinearLayout.VERTICAL
        words.addView(text(label, 15f, if (red) P.red else P.ink, bold = first))
        row.addView(words, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(12) })
        (if (narrow) words else row).addView(text(time, 13f, P.text2))
        return row
    }

    private data class SetupItem(val title: String, val sub: String, val action: String, val run: () -> Unit)

    // null until the first refresh: "" means "nothing left to set up", which must hide the tile
    private var lastSetupKey: String? = null

    private fun refresh() {
        renderRequests()
        val missing = missingPerms()
        val items = mutableListOf<SetupItem>()
        val ui = getSharedPreferences("ui", MODE_PRIVATE)
        // Android 13+ blocks SMS, call log and notification access for apps installed from
        // a file until "Allow restricted settings" is on. After the first try, go there.
        val restricted = Build.VERSION.SDK_INT >= 33
        if (missing.isNotEmpty()) {
            val tried = ui.getBoolean("tried_perms", false)
            items += if (restricted && tried)
                SetupItem("Permissions", "${missing.size} blocked by Android. In App info, tap ⋮ (top right) > Allow restricted settings, then come back.", "App info") {
                    ui.edit().putBoolean("tried_perms", false).apply() // back from there, Allow is here again
                    openAppInfo()
                }
            else SetupItem("Permissions", "${missing.size} still needed for calls, texts and contacts.", "Allow") {
                ui.edit().putBoolean("tried_perms", true).apply()
                requestPermissions(neededPerms(), 1)
            }
        }
        if (!notifAccess()) {
            val tried = ui.getBoolean("tried_notif", false)
            items += if (restricted && tried)
                SetupItem("Notification access", "If Android said it's restricted: App info > ⋮ > Allow restricted settings, then turn it on.", "App info") {
                    ui.edit().putBoolean("tried_notif", false).apply()
                    openAppInfo()
                }
            else SetupItem("Notification access", "So your notifications show on the laptop.", "Turn on") {
                ui.edit().putBoolean("tried_notif", true).apply()
                startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
            }
        }
        // rebuild only when something changed, so rows don't flicker every second
        val key = items.joinToString { it.title + it.sub }
        if (key != lastSetupKey) {
            lastSetupKey = key
            setupRows.removeAllViews()
            items.forEachIndexed { i, it -> setupRows.addView(setupRow(it, i == items.size - 1)) }
            setupTile.visibility = if (items.isEmpty()) View.GONE else View.VISIBLE
        }

        // off, the tile's own Turn on button says it all: no second switch and "Off" above it
        showBridge(bridgeRunning())
        renderLaptop()
        NowPlaying.state?.let { musicSeek.pos = it.now() }
        PcState.watch(true, tab == 0 && statsTile.isShown && !editing && statsTile.getGlobalVisibleRect(android.graphics.Rect()))
    }

    private fun setupRow(item: SetupItem, last: Boolean): View {
        val row = LinearLayout(this)
        row.orientation = LinearLayout.HORIZONTAL
        row.gravity = Gravity.CENTER_VERTICAL
        row.setPadding(0, dp(12), 0, dp(12))
        val dot = PulseDot(this).also { it.color = P.red; it.pulsing = true }
        row.addView(dot, LinearLayout.LayoutParams(dp(20), dp(20)))
        val texts = LinearLayout(this)
        texts.orientation = LinearLayout.VERTICAL
        texts.addView(text(item.title, 16f, P.ink, bold = true))
        texts.addView(text(item.sub, 13f, P.text2), margins(top = 2))
        row.addView(texts, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(12); it.marginEnd = dp(12) })
        val b = button(item.action, primary = true, small = true)
        b.setOnClickListener { item.run() }
        row.addView(b, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(38)))
        if (!last) {
            val wrap = LinearLayout(this)
            wrap.orientation = LinearLayout.VERTICAL
            wrap.addView(row)
            val line = View(this)
            line.setBackgroundColor(P.line)
            wrap.addView(line, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1)))
            return wrap
        }
        return row
    }

    // ---------------------------------------------------------------- building blocks

    private fun tile(): LinearLayout {
        val t = LinearLayout(this)
        t.orientation = LinearLayout.VERTICAL
        t.setPadding(dp(20), dp(18), dp(20), dp(20))
        t.background = rounded(P.tile, P.line, 26)
        return t
    }

    private fun caption(value: String, color: Int = P.text2): TextView {
        val t = text(value.uppercase(), 11f, color, bold = true)
        t.letterSpacing = 0.12f
        return t
    }

    private fun text(value: String, size: Float, color: Int, bold: Boolean = false): TextView {
        val t = TextView(this)
        t.text = value
        t.textSize = size
        t.setTextColor(color)
        t.typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
        t.setLineSpacing(0f, 1.18f)
        return t
    }

    /** Pill button: primary is ink-filled (white on dark), secondary is a quiet tile. */
    private fun button(label: String, primary: Boolean, small: Boolean = false): TextView {
        val t = text(label, if (small) 13f else 15f, if (primary) P.onInk else P.ink, bold = true)
        t.gravity = Gravity.CENTER
        t.setPadding(dp(if (small) 16 else 20), 0, dp(if (small) 16 else 20), 0)
        val fill = if (primary) P.ink else P.tile2
        t.background = RippleDrawable(ColorStateList.valueOf(if (primary) P.text2 else P.line), rounded(fill, 0, 24), null)
        t.isClickable = true
        t.isFocusable = true
        pressable(t)
        return t
    }

    /** A round icon with its label under it. */
    private fun roundTile(label: String, icon: Int, danger: Boolean): View {
        val t = LinearLayout(this)
        t.orientation = LinearLayout.VERTICAL
        t.gravity = Gravity.CENTER_HORIZONTAL
        t.isClickable = true
        t.isFocusable = true
        t.contentDescription = label
        val i = ImageView(this)
        i.setImageResource(icon)
        i.scaleType = ImageView.ScaleType.FIT_CENTER
        i.imageTintList = ColorStateList.valueOf(if (danger) P.red else P.ink)
        i.setPadding(dp(15), dp(15), dp(15), dp(15))
        i.background = RippleDrawable(ColorStateList.valueOf(P.line), rounded(P.tile2, 0, 26), null)
        t.addView(i, LinearLayout.LayoutParams(dp(52), dp(52)))
        t.addView(text(label, 12f, if (danger) P.red else P.text2).also {
            it.gravity = Gravity.CENTER; it.maxLines = 2
            it.setTextSize(android.util.TypedValue.COMPLEX_UNIT_PX, minOf(it.textSize, dpf(15f))) // also with big letters "Restart" mustn't break
        }, wrap(top = 8))
        pressable(t)
        return t
    }

    /** A captioned tile of rows with thin lines between them. */
    private fun group(name: String, rows: List<View>): LinearLayout {
        val t = tile()
        t.addView(caption(name))
        for ((i, r) in rows.withIndex()) {
            if (i > 0) t.addView(divider())
            t.addView(r, margins(top = if (i == 0) 4 else 0))
        }
        t.setPadding(dp(20), dp(18), dp(20), dp(10))
        return t
    }

    private fun divider(): View = View(this).also {
        it.setBackgroundColor(P.line)
        it.layoutParams = LinearLayout.LayoutParams(-1, dp(1)).also { lp -> lp.marginStart = dp(38) }
    }

    /** Icon, what it is, a few words, and an arrow when it opens a screen. */
    private fun row(icon: Int, name: String, sub: String, chevron: Boolean = false, action: () -> Unit): LinearLayout {
        val r = LinearLayout(this)
        r.orientation = LinearLayout.HORIZONTAL
        r.gravity = Gravity.CENTER_VERTICAL
        r.minimumHeight = dp(if (sub.isEmpty()) 52 else 62)
        r.isClickable = true
        r.isFocusable = true
        r.background = RippleDrawable(ColorStateList.valueOf(P.line), null, rounded(P.ink, 0, 12))
        val i = ImageView(this)
        i.setImageResource(icon)
        i.imageTintList = ColorStateList.valueOf(P.ink)
        r.addView(i, LinearLayout.LayoutParams(dp(22), dp(22)))
        val words = LinearLayout(this)
        words.orientation = LinearLayout.VERTICAL
        words.addView(text(name, 15f, P.ink, bold = true))
        if (sub.isNotEmpty()) words.addView(text(sub, 13f, P.text2))
        r.addView(words, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(16); it.marginEnd = dp(10) })
        if (chevron) {
            val c = ImageView(this)
            c.setImageResource(R.drawable.ic_chevron)
            c.imageTintList = ColorStateList.valueOf(P.text2)
            r.addView(c, LinearLayout.LayoutParams(dp(16), dp(16)))
        }
        r.setOnClickListener { action() }
        return r
    }

    private fun rowTitle(row: LinearLayout) = (row.getChildAt(1) as LinearLayout).getChildAt(0) as TextView

    /** The row's On or Off at its right end. */
    private fun valueOf(row: LinearLayout, value: String): TextView {
        val v = text(value, 14f, P.text2, bold = true)
        // with large text, a long value ("Same as phone") would leave the title one word per line
        v.maxWidth = (resources.configuration.screenWidthDp * resources.displayMetrics.density * 0.3f).toInt()
        v.gravity = Gravity.END
        row.addView(v)
        return v
    }

    /** A gentle squeeze under the finger. */
    @SuppressLint("ClickableViewAccessibility")
    private fun pressable(v: View) {
        v.setOnTouchListener { view, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> view.animate().scaleX(0.96f).scaleY(0.96f).setDuration(90).start()
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> view.animate().scaleX(1f).scaleY(1f).setDuration(160).start()
            }
            false
        }
    }

    private fun margins(top: Int = 0, bottom: Int = 0): LinearLayout.LayoutParams {
        val lp = LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT)
        lp.topMargin = dp(top)
        lp.bottomMargin = dp(bottom)
        return lp
    }

    private fun wrap(top: Int = 0): LinearLayout.LayoutParams {
        val lp = LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT)
        lp.topMargin = dp(top)
        return lp
    }

    private fun rounded(fill: Int, stroke: Int, radius: Int): GradientDrawable {
        val g = GradientDrawable()
        g.setColor(fill)
        g.cornerRadius = dp(radius).toFloat()
        if (stroke != 0) g.setStroke(dp(1), stroke)
        return g
    }

    private fun versionName(): String =
        try { packageManager.getPackageInfo(packageName, 0).versionName ?: "" } catch (e: Exception) { "" }

    // ----------------------------------------------------------------- actions

    /**
     * Android only lets an app read the wallpaper with All files access. Explain that first,
     * then open the exact settings switch for Nyx; Nyx uses it for the wallpaper and nothing else.
     */
    private fun askWallpaperAccess() {
        if (Build.VERSION.SDK_INT < 30) return
        android.app.AlertDialog.Builder(this)
            .setTitle("Show your real wallpaper?")
            .setMessage("Android only lets apps read the wallpaper with \"All files access\". Nyx uses it only to send a small copy of your wallpaper to your laptop. You can turn it off any time.")
            .setPositiveButton("Open settings") { _, _ ->
                val i = Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, android.net.Uri.parse("package:$packageName"))
                try { startActivity(i) } catch (e: Exception) {
                    try { startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)) } catch (x: Exception) { toast("Open Settings, Apps, Special access, All files access.") }
                }
            }
            .setNegativeButton("Not now", null)
            .keep()
    }

    private fun answerApproval(allow: Boolean) {
        val p = LinkService.instance?.pending ?: return
        LinkService.instance?.resolve(p.address, allow, p.id)
        renderApproval()
    }

    private fun pickPicture() {
        // the system photo picker: no storage permission, and only the one image is shared
        val i = if (Build.VERSION.SDK_INT >= 33) Intent(android.provider.MediaStore.ACTION_PICK_IMAGES)
        else Intent(Intent.ACTION_GET_CONTENT).setType("image/*")
        try { startActivityForResult(i, PICK_PICTURE) } catch (e: Exception) { toast("No photo picker on this phone.") }
    }

    private var autoClipButton: TextView? = null

    private fun autoClipLabel() = if (ClipAuto.enabled(this)) "On" else "Off"

    /**
     * Automatic phone -> laptop clipboard. Needs a one-time grant from the laptop over USB and
     * Display over other apps; walks you through whichever is missing.
     */
    private fun toggleAutoClip() {
        if (ClipAuto.enabled(this)) {
            ClipAuto.setEnabled(this, false)
            autoClipButton?.text = autoClipLabel()
            toast("Auto clipboard is off. Use Send clipboard instead.")
            return
        }
        when {
            !ClipAuto.canReadLogs(this) -> android.app.AlertDialog.Builder(this)
                .setTitle("Set up on the laptop first")
                .setMessage("Android 10 and newer don't let apps see the clipboard in the background. To send copies by themselves, plug this phone into the laptop by USB (with USB debugging on), then on the laptop open Nyx > Settings > Sharing > Automatic clipboard > Set up.\n\nThat lets Nyx read the phone's system log, where Android notes each copy. Nyx looks only for that note.")
                .setPositiveButton("OK", null)
                .keep()
            !ClipAuto.canOverlay(this) -> android.app.AlertDialog.Builder(this)
                .setTitle("One more switch")
                .setMessage("Allow Nyx to display over other apps. When you copy something, Nyx shows an invisible window for a split second to read it, since Android only lets the app in front read the clipboard.")
                .setPositiveButton("Open settings") { _, _ ->
                    startActivity(Intent(android.provider.Settings.ACTION_MANAGE_OVERLAY_PERMISSION, android.net.Uri.parse("package:$packageName")))
                }
                .setNegativeButton("Not now", null)
                .keep()
            else -> {
                ClipAuto.setEnabled(this, true)
                autoClipButton?.text = autoClipLabel()
                toast("Auto clipboard is on. If Android asks to allow access to device logs, tap Allow.")
            }
        }
    }

    /** Puts one of Nyx's buttons in quick settings: one tap on Android 13+, steps before that. */
    private fun addTile(c: Class<*>, label: String, icon: Int) {
        if (Build.VERSION.SDK_INT >= 33) {
            try {
                getSystemService(android.app.StatusBarManager::class.java).requestAddTileService(
                    android.content.ComponentName(this, c), label,
                    android.graphics.drawable.Icon.createWithResource(this, icon), mainExecutor
                ) { r ->
                    if (r == android.app.StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED) toast("$label is already in your quick settings.")
                }
                return
            } catch (e: Exception) {
            }
        }
        toast("Pull down quick settings twice, tap the pencil (Edit), and drag $label in.")
    }

    private fun pickFiles() {
        if (LinkService.instance == null || LinkService.linkKind.isEmpty()) { toast("The laptop isn't linked right now."); return }
        val i = Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
            .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true)
        @Suppress("DEPRECATION")
        try { startActivityForResult(i, PICK_FILES) } catch (e: Exception) { toast("No file picker on this phone.") }
    }

    @Deprecated("Activity result API needs androidx; plain Activity keeps the app dependency-free")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        @Suppress("DEPRECATION")
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == PICK_FILES && resultCode == RESULT_OK && data != null) {
            val svc = LinkService.instance ?: run { toast("The laptop isn't linked right now."); return }
            val uris = mutableListOf<android.net.Uri>()
            data.clipData?.let { clip -> for (i in 0 until clip.itemCount) uris.add(clip.getItemAt(i).uri) }
            if (uris.isEmpty()) data.data?.let { uris.add(it) }
            if (uris.size > 50) toast("The first 50 are sent. Send the rest after.")
            // opening one from a cloud drive can take a while: not on the screen's own thread
            kotlin.concurrent.thread(name = "pick") {
                val chosen = uris.take(50)
                val files = chosen.mapNotNull { FileShare.open(this, it) }
                runOnUiThread {
                    if (files.isEmpty()) { toast("Couldn't open that file."); return@runOnUiThread }
                    if (files.size < chosen.size) toast("${chosen.size - files.size} of them couldn't be opened.")
                    for (f in files) Requests.add("file:" + f.id, "Send " + f.name)
                    renderRequests()
                    svc.sendFiles(files)
                }
            }
            return
        }
        if (requestCode != PICK_PICTURE || resultCode != RESULT_OK) return
        val uri = data?.data ?: return
        Thread {
            val ok = Wallpaper.savePicked(this, uri)
            runOnUiThread {
                toast(if (ok) "Picture set. It shows on the laptop now." else "Could not read that picture.")
                renderApproval()
                loadThumb()
                if (ok) LinkService.instance?.sendWallpaper()
            }
        }.start()
    }

    private fun openAppInfo() {
        toast("Tap ⋮ at the top right, then Allow restricted settings.")
        startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, android.net.Uri.parse("package:$packageName")))
    }

    private fun toast(msg: String) = Toast.makeText(this, msg, Toast.LENGTH_LONG).show()

    private fun onControl(action: String, label: String) {
        if (action == "wake") { wake(); return }
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) {
            toast("The laptop isn't linked. It has to be on and running Nyx.")
            return
        }
        if (action == "restart" || action == "shutdown") {
            android.app.AlertDialog.Builder(this)
                .setTitle("$label the laptop?")
                .setMessage("It waits 15 seconds first. You can cancel from here or on the laptop.")
                .setPositiveButton(label) { _, _ -> svc.laptopCommand(action); Requests.add(action, label); renderRequests() }
                .setNegativeButton("Keep it on", null)
                .keep()
            return
        }
        svc.laptopCommand(action)
        Requests.add(action, label)
        renderRequests()
    }

    /** Wake-on-LAN magic packet. Works from sleep when the laptop's Wi-Fi supports it. */
    private fun wake() {
        val cur = Pairing.current(this)
        if (cur == null) { toast("Pair with a laptop first."); return }
        // no "already awake" check: a laptop that just fell asleep can still look linked for a
        // moment, and the signal does nothing to one that's awake
        val macs = cur.second.optJSONArray("macs")
        if (macs == null || macs.length() == 0) { toast("Link to the laptop once more so Nyx can learn how to wake it."); return }
        val bcast = cur.second.optJSONArray("bcast") ?: org.json.JSONArray()
        // a laptop that just fell asleep can still look linked: ask it to answer instead of trusting that
        if (LinkService.linkKind.isNotEmpty()) LinkService.instance?.requestPowerLog()
        // done when the laptop links up again; the card says so if it doesn't within a while
        if (Requests.items.none { it.kind == "wake" && it.state == Requests.WAITING }) Requests.add("wake", "Wake")
        renderRequests()
        Thread {
            val n = try { WakeOnLan.send(macs, bcast) } catch (e: Exception) { 0 }
            runOnUiThread {
                if (n == 0) { Requests.finish("wake", false, "Couldn't send the wake signal. Is the phone on Wi-Fi?"); renderRequests() }
            }
        }.start()
    }

    private fun onLaptopEvent(e: org.json.JSONObject) {
        when (e.optString("t")) {
            "pc_result", "file_done" -> renderRequests()
            "power_log" -> { renderRequests(); renderLaptop() }
            "approval" -> renderApproval()
            "link" -> {
                renderRequests()
                renderLaptop()
                if (e.optString("kind").isNotEmpty()) LinkService.instance?.requestPowerLog()
            }
        }
    }

    // ----------------------------------------------------------------- logic

    private fun neededPerms(): Array<String> {
        val p = mutableListOf(
            Manifest.permission.READ_PHONE_STATE,
            Manifest.permission.READ_CALL_LOG,
            Manifest.permission.ANSWER_PHONE_CALLS,
            Manifest.permission.CALL_PHONE,
            Manifest.permission.READ_SMS,
            Manifest.permission.SEND_SMS,
            Manifest.permission.RECEIVE_SMS,
            Manifest.permission.READ_CONTACTS
        )
        if (Build.VERSION.SDK_INT >= 31) p.add(Manifest.permission.BLUETOOTH_CONNECT)
        if (Build.VERSION.SDK_INT >= 33) p.add(Manifest.permission.POST_NOTIFICATIONS)
        return p.toTypedArray()
    }

    private fun missingPerms(): List<String> =
        neededPerms().filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }

    private fun notifAccess(): Boolean = NotifListener.hasAccess(this)

    private fun bridgeRunning(): Boolean = LinkService.instance != null

    private fun showBridge(on: Boolean) {
        bridgeSwitch.set(on)
        heroTop.visibility = if (on) View.VISIBLE else View.GONE
    }

    private fun toggleBridge() {
        if (bridgeRunning()) {
            stopService(Intent(this, LinkService::class.java))
            BridgeRestart.remember(this, false)
            showBridge(false)
            return
        }
        // (without the Nearby devices permission it links over Wi-Fi and the cable; Set up asks for it)
        try {
            startForegroundService(Intent(this, LinkService::class.java))
        } catch (e: Exception) {
            toast("Android didn't let the bridge start: " + (e.message ?: e.javaClass.simpleName))
            showBridge(false)
            return
        }
        BridgeRestart.remember(this, true)
        showBridge(true)
    }
}
