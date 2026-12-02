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
 * Three tabs: Home (the link, anything that needs you, shortcuts, laptop controls and its
 * on/off log), Tools (everything the phone can do for the laptop) and Settings.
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
    private lateinit var heroDetail: TextView
    private lateinit var bridgeSwitch: PillSwitch

    private lateinit var setupTile: LinearLayout
    private lateinit var requestsTile: LinearLayout
    private lateinit var requestsRows: LinearLayout
    private var requestsKey = ""
    private lateinit var setupRows: LinearLayout

    private lateinit var approvalBox: LinearLayout
    private lateinit var approvalText: TextView

    private val controlTiles = mutableListOf<View>()
    private lateinit var wakeTile: View
    private lateinit var laptopResult: TextView

    private lateinit var wallThumb: ImageView
    private lateinit var pictureText: TextView
    private lateinit var realWallpaper: TextView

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

        val home = page(
            header(), update(), hero(), approval(), setup(), requests(), laptopMusic(), shortcuts(), controls(), log())
        val tools = page(title("Tools"), shareTools(), phoneTools())
        val settings = page(title("Settings"), looks(), sharing(), music(), picture(), updateSettings(),
            text("Nyx " + versionName() + "\nNo account, no cloud. Everything stays between your phone and laptop.", 12f, P.text2).also { it.gravity = Gravity.CENTER })
        pages = listOf(home, tools, settings)

        val stack = FrameLayout(this)
        for (p in pages) stack.addView(p, FrameLayout.LayoutParams(-1, -1))
        val root = LinearLayout(this)
        root.orientation = LinearLayout.VERTICAL
        root.setBackgroundColor(P.canvas)
        root.fitsSystemWindows = true
        root.addView(stack, LinearLayout.LayoutParams(-1, 0, 1f))
        root.addView(tabBar(), LinearLayout.LayoutParams(-1, dp(64)))
        setContentView(root)
        showTab(savedInstanceState?.getInt("tab") ?: 0)
        handleMicStart(intent)
    }

    // -------------------------------------------------------------------- tabs

    private lateinit var pages: List<ScrollView>
    private val tabs = mutableListOf<LinearLayout>()
    private var tab = 0

    private fun page(vararg parts: View): ScrollView {
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        col.setPadding(dp(16), dp(20), dp(16), dp(24))
        for ((i, v) in parts.withIndex()) col.addView(v, margins(top = if (i == 0) 0 else 12, bottom = if (i == 0) 8 else 0))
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
        tab = n
        for ((j, p) in pages.withIndex()) p.visibility = if (j == n) View.VISIBLE else View.GONE
        for ((j, t) in tabs.withIndex()) {
            val color = if (j == n) P.ink else P.text2
            t.isSelected = j == n
            (t.getChildAt(0) as ImageView).imageTintList = ColorStateList.valueOf(color)
            (t.getChildAt(1) as TextView).setTextColor(color)
        }
        if (!changed) return
        pages[n].alpha = 0f
        pages[n].animate().alpha(1f).setDuration(160).setInterpolator(DecelerateInterpolator()).start()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putInt("tab", tab)
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        @Suppress("DEPRECATION")
        if (tab != 0) showTab(0) else super.onBackPressed()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleMicStart(intent)
    }

    // ------------------------------------------------------------ microphone

    private val MIC_PERM = 52
    private val PHOTOS_PERM = 53
    private var photosButton: TextView? = null

    private fun photosLabel() = if (PhotoShare.allowed(this)) "On" else "Off"

    /** Recent photos and screenshots on the laptop: asks Android for photo access once. */
    private fun togglePhotos() {
        if (PhotoShare.allowed(this)) {
            android.app.AlertDialog.Builder(this)
                .setTitle("Photos on laptop")
                .setMessage("Your laptop shows your photo albums as small previews, and gets a full picture only when you click it there. To stop, remove Nyx's photo access in Android's settings.")
                .setPositiveButton("Open settings") { _, _ ->
                    startActivity(Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        android.net.Uri.fromParts("package", packageName, null)))
                }
                .setNegativeButton("Keep on", null)
                .show()
            return
        }
        val perms = if (android.os.Build.VERSION.SDK_INT >= 34)
            arrayOf(PhotoShare.permission(), android.Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
        else arrayOf(PhotoShare.permission())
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

    private fun refreshMicButton() {
        if (::controlButton.isInitialized)
            controlButton.visibility = if (ControlService.enabled(this) || ControlSwitch.canToggle(this)) View.GONE else View.VISIBLE
        if (::micButton.isInitialized) micButton.text = if (MicService.running) "Stop microphone" else "Microphone"
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == PHOTOS_PERM) {
            photosButton?.text = photosLabel()
            if (PhotoShare.allowed(this)) {
                PhotoShare.start(this)
                PhotoShare.sendList(this) // the laptop's photo card fills in now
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
    }

    override fun onResume() {
        super.onResume()
        // watching for copies has to start (or restart) while Nyx is in front on Android 13+
        ClipAuto.start(this, inFront = true)
        autoClipButton?.text = autoClipLabel()
        photosButton?.text = photosLabel()
        refreshMicButton()
        // the bridge should be on but isn't (killed, or an update stopped it): bring it back
        if (bridgeRunning()) BridgeRestart.remember(this, true)
        else if (BridgeRestart.wanted(this)) toggleBridge()
        handler.post(tick)
        LinkService.onLaptopEvent = { onLaptopEvent(it) }
        Updates.onChange = { renderUpdate() }
        Updates.schedule(this)
        Updates.checkIfDue(this)
        renderUpdate()
        resumeUpdate()
        LaptopMedia.onChange = { renderLaptopMusic() }
        renderLaptopMusic()
        renderLaptop()
        renderApproval()
        loadThumb()
        LinkService.instance?.requestPowerLog()
        // back from the All files access switch: send the real wallpaper straight away
        val canRead = Wallpaper.canReadWallpaper()
        if (canRead && !hadWallpaperAccess) LinkService.instance?.sendWallpaper()
        hadWallpaperAccess = canRead
        // ask once, after the app is set up: the laptop's phone card looks empty without it
        val ui = getSharedPreferences("ui", MODE_PRIVATE)
        if (!canRead && !Wallpaper.hasCustom(this) && Build.VERSION.SDK_INT >= 30 &&
            LinkService.instance != null && !ui.getBoolean("asked_wallpaper", false)) {
            ui.edit().putBoolean("asked_wallpaper", true).apply()
            askWallpaperAccess()
        }
    }

    private var hadWallpaperAccess = false

    override fun onPause() {
        super.onPause()
        handler.removeCallbacks(tick)
        LinkService.onLaptopEvent = null
        LaptopMedia.onChange = null
        Updates.onChange = null
    }

    // ---------------------------------------------------------------- sections

    private lateinit var updateTile: LinearLayout
    private lateinit var updateTitle: TextView
    private lateinit var updateText: TextView
    private lateinit var updateGo: TextView
    private lateinit var updateState: TextView
    private lateinit var updateAuto: TextView
    private var updateAfterAllow = false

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
        val daily = row(R.drawable.ic_refresh, "Check once a day", "") { Updates.setAuto(this, !Updates.auto(this)); renderUpdate() }
        updateAuto = valueOf(daily, "")
        t.addView(daily)
        t.addView(divider())
        t.addView(row(R.drawable.ic_check, "Check now", "") { Updates.check(this, byHand = true) })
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
            at > 0 -> "Nyx ${versionName()} is up to date. Last checked " +
                java.text.SimpleDateFormat("d MMM, HH:mm", java.util.Locale.getDefault()).format(java.util.Date(at)) + "."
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
                    updateAfterAllow = true
                    try {
                        startActivity(Intent(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, android.net.Uri.fromParts("package", packageName, null)))
                    } catch (e: Exception) { updateAfterAllow = false; toast("Open Android's settings and allow Nyx to install unknown apps.") }
                }
                .setNegativeButton("Not now", null)
                .show()
            return
        }
        Updates.clearNotice(this)
        Updates.install(this, r)
    }

    /** Back from Android's "install unknown apps" switch: carry on. */
    private fun resumeUpdate() {
        if (!updateAfterAllow) return
        updateAfterAllow = false
        if (packageManager.canRequestPackageInstalls()) startUpdate()
    }

    private lateinit var musicTile: LinearLayout
    private lateinit var musicArt: ImageView
    private lateinit var musicTitle: TextView
    private lateinit var musicArtist: TextView
    private lateinit var musicPrev: ImageView
    private lateinit var musicPlay: ImageView
    private lateinit var musicNext: ImageView

    /** What's playing on the laptop, with play/pause and skip. Only shown while something is. */
    private fun laptopMusic(): View {
        val t = tile()
        musicTile = t
        t.addView(caption("Playing on your laptop"))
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
        row.addView(musicArt, LinearLayout.LayoutParams(dp(60), dp(60)))
        val texts = LinearLayout(this)
        texts.orientation = LinearLayout.VERTICAL
        musicTitle = text("", 16f, P.ink, bold = true).also { it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END }
        musicArtist = text("", 13f, P.text2).also { it.maxLines = 1; it.ellipsize = android.text.TextUtils.TruncateAt.END }
        texts.addView(musicTitle)
        texts.addView(musicArtist, margins(top = 2))
        row.addView(texts, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(14) })
        t.addView(row, margins(top = 12))

        val btns = LinearLayout(this)
        btns.orientation = LinearLayout.HORIZONTAL
        musicPrev = mediaButton(R.drawable.ic_prev, primary = false, "Previous") { LaptopMedia.command("prev") }
        musicPlay = mediaButton(R.drawable.ic_play, primary = true, "Play or pause") { LaptopMedia.command("play_pause") }
        musicNext = mediaButton(R.drawable.ic_next, primary = false, "Next") { LaptopMedia.command("next") }
        for ((i, b) in listOf(musicPrev, musicPlay, musicNext).withIndex())
            btns.addView(b, LinearLayout.LayoutParams(0, dp(48), 1f).also { if (i > 0) it.marginStart = dp(8) })
        t.addView(btns, margins(top = 14))
        t.visibility = View.GONE
        return t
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
        val s = LaptopMedia.state
        musicTile.visibility = if (s == null) View.GONE else View.VISIBLE
        if (s == null) return
        musicTitle.text = s.title
        musicArtist.text = listOf(s.artist, s.app).filter { it.isNotEmpty() }.joinToString(" · ")
        if (s.art != null) musicArt.setImageBitmap(s.art) else { musicArt.setImageResource(R.drawable.ic_speaker); musicArt.scaleType = ImageView.ScaleType.CENTER }
        if (s.art != null) musicArt.scaleType = ImageView.ScaleType.CENTER_CROP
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
        // a Nyx sheet from the bottom: same tiles, an icon per way, a red dot on the one in use
        val dialog = android.app.Dialog(this)
        dialog.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE)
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
                dialog.dismiss()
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
        val frame = android.widget.FrameLayout(this)
        frame.setPadding(dp(12), 0, dp(12), dp(16))
        frame.addView(sheet)
        dialog.setContentView(frame)
        dialog.window?.let { w ->
            w.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(android.graphics.Color.TRANSPARENT))
            w.setGravity(Gravity.BOTTOM)
            w.setLayout(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT)
            w.setWindowAnimations(android.R.style.Animation_InputMethod) // slides up from the bottom
        }
        dialog.show()
    }

    private fun hero(): View {
        val t = tile()
        val top = LinearLayout(this)
        top.orientation = LinearLayout.HORIZONTAL
        top.gravity = Gravity.CENTER_VERTICAL
        heroWord = DotTextView(this, 4.4f)
        heroWord.color = P.ink
        heroWord.offColor = P.dotOff
        top.addView(heroWord)
        top.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f))
        val sw = LinearLayout(this)
        sw.orientation = LinearLayout.VERTICAL
        sw.gravity = Gravity.CENTER
        bridgeSwitch = PillSwitch(this).also {
            it.ink = P.ink; it.track = P.line; it.canvasColor = P.onInk; it.red = P.red
            it.onToggle = { toggleBridge() }
            it.contentDescription = "Bridge"
        }
        sw.addView(bridgeSwitch, LinearLayout.LayoutParams(dp(58), dp(34)))
        sw.addView(text("Bridge", 12f, P.text2), wrap(top = 2))
        sw.setOnClickListener { toggleBridge() }
        top.addView(sw, LinearLayout.LayoutParams(dp(64), -2))
        t.addView(top)
        heroName = text("", 20f, P.ink, bold = true)
        t.addView(heroName, margins(top = 14))
        heroDetail = text("", 14f, P.text2)
        t.addView(heroDetail, margins(top = 2))
        return t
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
            Triple("Shut down", "shutdown", R.drawable.ic_power))
        val r = LinearLayout(this)
        r.orientation = LinearLayout.HORIZONTAL
        for ((label, action, icon) in items) {
            val b = roundTile(label, icon, danger = action == "shutdown")
            b.setOnClickListener { onControl(action, label) }
            r.addView(b, LinearLayout.LayoutParams(0, -2, 1f))
            if (action == "wake") wakeTile = b else controlTiles.add(b)
        }
        t.addView(r, margins(top = 14))
        laptopResult = text("", 13f, P.text2)
        laptopResult.visibility = View.GONE
        t.addView(laptopResult, margins(top = 12))
        return t
    }

    // --------------------------------------------------------------- shortcuts

    private class Shortcut(val id: String, val label: String, val icon: Int, val action: () -> Unit)

    private val allShortcuts by lazy { listOf(
        Shortcut("files", "Send files", R.drawable.ic_send) { pickFiles() },
        Shortcut("clip", "Clipboard", R.drawable.ic_clip) { sendClipboard() },
        Shortcut("remote", "Mousepad", R.drawable.ic_touchpad) { startActivity(Intent(this, TouchpadActivity::class.java)) },
        Shortcut("shots", "Screenshots", R.drawable.ic_image) { startActivity(Intent(this, ShotsActivity::class.java)) }, // the laptop's
        Shortcut("show", "Show screen", R.drawable.ic_phone) { startActivity(Intent(this, MirrorStartActivity::class.java)) },
        Shortcut("screen", "Second screen", R.drawable.ic_monitor) { startActivity(Intent(this, ScreenActivity::class.java)) },
        Shortcut("webcam", "Webcam", R.drawable.ic_camera) { startActivity(Intent(this, CameraActivity::class.java)) },
        Shortcut("mic", "Microphone", R.drawable.ic_mic) { toggleMic() },
        Shortcut("sound", "Sound on laptop", R.drawable.ic_speaker) { toggleSound() },
        Shortcut("pad", "Controller", R.drawable.ic_gamepad) { startActivity(Intent(this, ControllerActivity::class.java)) },
    ) }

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
        // up to four fill a row; more than that keep to four columns, so they line up
        for (line in items.chunked(4)) {
            val r = LinearLayout(this)
            r.orientation = LinearLayout.HORIZONTAL
            for (s in line) {
                val b = roundTile(s.label, s.icon, danger = false)
                b.setOnClickListener { s.action() }
                r.addView(b, LinearLayout.LayoutParams(0, -2, 1f))
            }
            if (items.size > 4) repeat(4 - line.size) { r.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f)) }
            shortcutRows.addView(r, margins(top = if (shortcutRows.childCount == 0) 6 else 16))
        }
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

    /** A Nyx sheet from the bottom (it scrolls when the phone is too short for it). */
    private fun showSheet(sheet: View): android.app.Dialog {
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
        super.onDestroy()
    }

    private fun toggleSound() {
        if (AudioShareService.running) AudioShareService.instance?.finish(tell = true)
        else startActivity(Intent(this, AudioStartActivity::class.java))
    }

    private fun looks(): View {
        val now = Looks.get(this)
        val r = row(if (P.dark) R.drawable.ic_moon else R.drawable.ic_sun, "Light or dark", "Tap to change") { setLooks(Looks.next(now)) }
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

    private fun sendClipboard() = toast(ClipShare.say(ClipShare.sendCurrent(this, onlyIfNew = false)))

    private fun shareTools(): View = group("Send and control", listOf(
        row(R.drawable.ic_send, "Send files", "To Downloads/Nyx on the laptop") { pickFiles() },
        row(R.drawable.ic_clip, "Send clipboard", "What you copied last") { sendClipboard() },
        row(R.drawable.ic_touchpad, "Mousepad", "Pointer, keys, media and slides", chevron = true) { startActivity(Intent(this, TouchpadActivity::class.java)) },
        row(R.drawable.ic_gamepad, "Controller", "Play the laptop's games: Xbox or PlayStation layout", chevron = true) { startActivity(Intent(this, ControllerActivity::class.java)) },
        row(R.drawable.ic_image, "Laptop screenshots", "See the newest ones here", chevron = true) { startActivity(Intent(this, ShotsActivity::class.java)) },
    ))

    private fun phoneTools(): View {
        val mic = row(R.drawable.ic_mic, "Microphone", "The laptop hears through this phone") { toggleMic() }
        micButton = rowTitle(mic)
        return group("Use this phone for", listOf(
            row(R.drawable.ic_phone, "Show screen", "Mirror this phone on the laptop", chevron = true) { startActivity(Intent(this, MirrorStartActivity::class.java)) },
            row(R.drawable.ic_monitor, "Second screen", "More room for the laptop", chevron = true) { startActivity(Intent(this, ScreenActivity::class.java)) },
            row(R.drawable.ic_camera, "Webcam", "The laptop uses this camera", chevron = true) { startActivity(Intent(this, CameraActivity::class.java)) },
            mic,
            row(R.drawable.ic_speaker, "Sound on laptop", "Play this phone through its speakers") { toggleSound() }
        ))
    }

    private fun sharing(): View {
        val auto = row(R.drawable.ic_clip, "Auto clipboard", "Copies go to the laptop by themselves") { toggleAutoClip() }
        autoClipButton = valueOf(auto, autoClipLabel())
        val photos = row(R.drawable.ic_image, "Photos on laptop", "Your albums, as small previews") { togglePhotos() }
        photosButton = valueOf(photos, photosLabel())
        val t = group("Sharing", listOf(
            photos,
            auto,
            row(R.drawable.ic_grid, "Clipboard tile", "Adds Send clipboard to quick settings") { addClipTile() }
        ))
        // taps from the laptop need Android's accessibility switch, which only you can turn on
        controlButton = button("Allow laptop control", primary = false, small = true)
        controlButton.setOnClickListener {
            ControlSwitch.present(this, true) // listed again so you can switch it on
            toast("Settings > Accessibility > Installed apps > Nyx: control from laptop > on.")
            startActivity(Intent(android.provider.Settings.ACTION_ACCESSIBILITY_SETTINGS))
        }
        t.addView(controlButton, LinearLayout.LayoutParams(-1, dp(44)).also { it.topMargin = dp(10) })
        return t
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
        seg.visibility = View.GONE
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
        refresh.visibility = View.GONE
        head.addView(refresh, LinearLayout.LayoutParams(dp(36), dp(36)))
        logMore = text("Show all", 13f, P.ink, bold = true)
        logMore.gravity = Gravity.CENTER_VERTICAL
        logMore.setPadding(dp(12), 0, dp(4), 0)
        logMore.setOnClickListener {
            logOpen = !logOpen
            if (!logOpen) { logDays = 1; paintSeg() }
            seg.visibility = if (logOpen) View.VISIBLE else View.GONE
            refresh.visibility = seg.visibility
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

    private val timeFmt = java.text.SimpleDateFormat("EEE d MMM, HH:mm", java.util.Locale.getDefault())

    private fun renderLaptop() {
        if (!::heroName.isInitialized) return
        val cur = Pairing.current(this)
        val linked = LinkService.linkKind
        val running = bridgeRunning()
        heroName.text = cur?.second?.optString("name")?.takeIf { it.isNotEmpty() } ?: if (cur == null) "No laptop yet" else "Laptop"
        heroWord.text = when {
            linked.isNotEmpty() -> "Linked"
            !running -> "Off"
            cur == null -> "Pair"
            else -> "Waiting"
        }
        heroWord.color = if (linked.isNotEmpty() || !running) P.ink else P.ink
        heroDetail.text = when {
            linked.isNotEmpty() -> when (linked) { "Wi-Fi" -> "Over Wi-Fi, encrypted"; "USB" -> "Over the USB cable, encrypted"; else -> "Over Bluetooth" }
            // what's wrong, when something is
            running && (LinkService.status.startsWith("error") || LinkService.status == "Bluetooth is off") && cur != null ->
                LinkService.status.replaceFirstChar { it.uppercase() } + ". Wi-Fi and USB still link by themselves."
            !running -> "Turn the bridge on so your laptop can reach this phone."
            cur == null -> "On the same Wi-Fi, press Pair in Nyx on the laptop and check both show the same code."
            else -> cur.second.optLong("last_seen", 0).let {
                if (it > 0) "Last seen " + timeFmt.format(java.util.Date(it)) + ". Links by itself on the same Wi-Fi."
                else "Links by itself when both are on the same Wi-Fi."
            }
        }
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

        val log = cur?.second?.optJSONArray("power_log")
        // this runs every second: only rebuild the list when it would look different
        val key = "$logDays|${startOfToday()}|${cur == null}|${log?.toString()?.hashCode()}"
        if (key == lastLogKey) return
        lastLogKey = key
        logList.removeAllViews()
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
                    " Last: " + label.lowercase() + ", " + timeFmt.format(java.util.Date(last.optLong("time"))) + ".",
                14f, P.text2), margins(top = 4, bottom = 4))
            return
        }
        val hourFmt = java.text.SimpleDateFormat("HH:mm", java.util.Locale.getDefault())
        val n = minOf(items.size, if (!logOpen) 3 else if (logDays == 1) 12 else 30)
        for (i in 0 until n) {
            val item = items[i]
            val (label, red) = labelOf(item.optString("kind"))
            val time = item.optLong("time")
            val shown = if (time >= today) hourFmt.format(java.util.Date(time)) else timeFmt.format(java.util.Date(time))
            logList.addView(logRow(label, shown, red, first = i == 0, last = i == n - 1))
        }
    }

    /** One timeline entry: a dot on a thin rail, what happened, and when. */
    private fun logRow(label: String, time: String, red: Boolean, first: Boolean, last: Boolean): View {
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
        row.addView(text(label, 15f, if (red) P.red else P.ink, bold = first),
            LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).also { it.marginStart = dp(12) })
        row.addView(text(time, 13f, P.text2))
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
                SetupItem("Permissions", "${missing.size} blocked by Android. In App info, tap ⋮ (top right) > Allow restricted settings, then come back.", "App info") { openAppInfo() }
            else SetupItem("Permissions", "${missing.size} still needed for calls, texts and contacts.", "Allow") {
                ui.edit().putBoolean("tried_perms", true).apply()
                requestPermissions(neededPerms(), 1)
            }
        }
        if (!notifAccess()) {
            val tried = ui.getBoolean("tried_notif", false)
            items += if (restricted && tried)
                SetupItem("Notification access", "If Android said it's restricted: App info > ⋮ > Allow restricted settings, then turn it on.", "App info") { openAppInfo() }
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

        bridgeSwitch.set(bridgeRunning())
        renderLaptop()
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
        t.addView(text(label, 12f, if (danger) P.red else P.text2).also { it.gravity = Gravity.CENTER; it.maxLines = 2 }, wrap(top = 8))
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
                    startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION))
                }
            }
            .setNegativeButton("Not now", null)
            .show()
    }

    private fun answerApproval(allow: Boolean) {
        val p = LinkService.instance?.pending ?: return
        LinkService.instance?.resolve(p.address, allow)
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
                .setMessage("Android 10 and newer don't let apps see the clipboard in the background. To send copies by themselves, plug this phone into the laptop by USB (with USB debugging on), then on the laptop open Nyx > Settings > Set up automatic clipboard.\n\nThat lets Nyx read the phone's system log, where Android notes each copy. Nyx looks only for that note.")
                .setPositiveButton("OK", null)
                .show()
            !ClipAuto.canOverlay(this) -> android.app.AlertDialog.Builder(this)
                .setTitle("One more switch")
                .setMessage("Allow Nyx to display over other apps. When you copy something, Nyx shows an invisible window for a split second to read it, since Android only lets the app in front read the clipboard.")
                .setPositiveButton("Open settings") { _, _ ->
                    startActivity(Intent(android.provider.Settings.ACTION_MANAGE_OVERLAY_PERMISSION, android.net.Uri.parse("package:$packageName")))
                }
                .setNegativeButton("Not now", null)
                .show()
            else -> {
                ClipAuto.setEnabled(this, true)
                autoClipButton?.text = autoClipLabel()
                toast("Auto clipboard is on. If Android asks to allow access to device logs, tap Allow.")
            }
        }
    }

    /** Puts the "Send clipboard" button in quick settings: one tap on Android 13+, steps before that. */
    private fun addClipTile() {
        if (Build.VERSION.SDK_INT >= 33) {
            try {
                getSystemService(android.app.StatusBarManager::class.java).requestAddTileService(
                    android.content.ComponentName(this, ClipTile::class.java), "Send clipboard",
                    android.graphics.drawable.Icon.createWithResource(this, R.drawable.ic_stat_nyx), mainExecutor
                ) { r ->
                    if (r == android.app.StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED)
                        toast("Send clipboard is already in your quick settings.")
                }
                return
            } catch (e: Exception) {
            }
        }
        toast("Pull down quick settings twice, tap the pencil (Edit), and drag Send clipboard in.")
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
            val uris = mutableListOf<android.net.Uri>()
            data.clipData?.let { clip -> for (i in 0 until clip.itemCount) uris.add(clip.getItemAt(i).uri) }
            if (uris.isEmpty()) data.data?.let { uris.add(it) }
            val files = uris.take(20).mapNotNull { FileShare.open(this, it) }
            if (files.isEmpty()) { toast("Couldn't open that file."); return }
            for (f in files) Requests.add("file:" + f.name, "Send " + f.name)
            renderRequests()
            LinkService.instance?.sendFiles(files) { problem ->
                if (problem != null) {
                    for (f in files) Requests.finish("file:" + f.name, ok = false, msg = problem)
                    renderRequests()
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

    /** The line under the controls: hidden until there's something to say. */
    private fun showResult(msg: String) {
        laptopResult.text = msg
        laptopResult.visibility = if (msg.isEmpty()) View.GONE else View.VISIBLE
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
                .show()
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
        // done when the laptop links up again; the card says so if it doesn't within a while
        // a laptop that just fell asleep can still look linked: ask it to answer instead of trusting that
        if (LinkService.linkKind.isNotEmpty()) LinkService.instance?.requestPowerLog()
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
            "pc_result" -> {
                val action = e.optString("action")
                if (action.startsWith("link_") && !e.optBoolean("ok")) { Requests.finish(action, false, e.optString("msg")); renderRequests(); return }
                if (action == "cancel") {
                    // the countdown was stopped: say so on the restart / shut down line
                    Requests.items.lastOrNull { it.kind == "restart" || it.kind == "shutdown" }?.let {
                        it.cancelUntil = 0
                        it.msg = if (e.optBoolean("ok")) "Cancelled." else e.optString("msg")
                    }
                } else Requests.finish(action, e.optBoolean("ok"), e.optString("msg"))
                renderRequests()
            }
            "power_log" -> {
                // only an awake laptop answers
                if (Requests.finish("wake", true, "The laptop is awake.")) renderRequests()
                renderLaptop()
            }
            "approval" -> renderApproval()
            "file_done" -> {
                Requests.finish("file:" + e.optString("name"), e.optBoolean("ok"), if (e.optBoolean("ok")) "Sent." else e.optString("msg"))
                renderRequests()
            }
            "link" -> {
                if (e.optString("kind").isNotEmpty()) Requests.finish("wake", true, "The laptop is awake.")
                when (e.optString("kind")) {
                    "USB" -> Requests.finish("link_usb", true, "Linked over the USB cable.")
                    "Wi-Fi" -> Requests.finish("link_wifi", true, "Linked over Wi-Fi.")
                }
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

    private fun toggleBridge() {
        if (bridgeRunning()) {
            stopService(Intent(this, LinkService::class.java))
            BridgeRestart.remember(this, false)
            bridgeSwitch.set(false)
            return
        }
        if (Build.VERSION.SDK_INT >= 31 &&
            checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED
        ) {
            toast("Allow the Nearby devices permission first.")
            return
        }
        try {
            startForegroundService(Intent(this, LinkService::class.java))
        } catch (e: Exception) {
            toast("Android didn't let the bridge start: " + (e.message ?: e.javaClass.simpleName))
            bridgeSwitch.set(false)
            return
        }
        BridgeRestart.remember(this, true)
        bridgeSwitch.set(true)
    }
}
