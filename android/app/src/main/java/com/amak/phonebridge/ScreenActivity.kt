package com.amak.phonebridge

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.media.AudioAttributes
import android.media.AudioFocusRequest
import android.media.AudioManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.util.Base64
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.BaseAdapter
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.GridView
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.SeekBar
import android.widget.TextView
import org.json.JSONArray
import org.json.JSONObject
import java.io.DataInputStream
import java.net.ServerSocket
import java.net.Socket
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.math.roundToInt

/**
 * The phone as a second screen for the laptop. Full screen, landscape. The laptop sends a
 * fresh key over Nyx's encrypted link; this screen then listens once on a free port, the
 * laptop connects and streams its display as H.264 video (JPEG pictures from older laptop
 * apps), sealed with AES-256-GCM. Fingers go back over the link as real touch, so it works
 * like a touchscreen and the laptop's own mouse pointer stays where it is.
 *
 * A slim bar at the top (it tucks itself away) has Apps (open any of the laptop's apps right
 * here), Windows (bring an open one over, or send it back), Keyboard, Sound and Stop.
 */
class ScreenActivity : Activity() {

    companion object {
        private const val CHANNEL = "second_screen"
        private const val NOTIF_ID = 4712
        private const val MAX_FRAME = 8 * 1024 * 1024

        @Volatile private var keyAt = 0L
        /** The laptop's key for one session. An offer nobody took up is forgotten after two minutes. */
        @Volatile private var pendingKey: ByteArray? = null
            get() = if (android.os.SystemClock.elapsedRealtime() - keyAt < 120_000) field else null
            set(v) { field = v; keyAt = android.os.SystemClock.elapsedRealtime() }
        @Volatile private var current: ScreenActivity? = null
        /** Start with the laptop's sound? Null: this laptop's Nyx can't send it. */
        @Volatile private var soundOffer: Boolean? = null
        /** The laptop offers video (Nyx 1.10 on); the display's size. */
        @Volatile private var videoOffer = false
        @Volatile private var offerW = 0
        @Volatile private var offerH = 0

        /** The laptop's own "With sound" box was switched. */
        fun soundFromLaptop(on: Boolean) {
            val open = current ?: return
            open.runOnUiThread { if (on) open.startSound() else open.stopSound() }
        }

        /** The laptop offered a session: hand the key to the open screen, or ask to open it. */
        fun offer(c: Context, key: ByteArray, withSound: Boolean?, video: Boolean = false, w: Int = 0, h: Int = 0) {
            pendingKey = key
            soundOffer = withSound
            videoOffer = video
            offerW = w.coerceIn(0, 8192); offerH = h.coerceIn(0, 8192)
            val open = current
            if (open != null) { open.runOnUiThread { open.begin() }; return }
            if (AskCheck.openIfInFront(c.applicationContext, Intent(c.applicationContext, ScreenActivity::class.java))) return
            notifyOffer(c.applicationContext)
        }

        /** The laptop's open windows, after the Windows button asked for them. */
        fun windows(items: JSONArray) {
            val open = current ?: return
            open.runOnUiThread { open.showWindows(items) }
        }

        /** The laptop's apps, after Apps asked for them. */
        fun apps(items: JSONArray) {
            val open = current ?: return
            open.runOnUiThread { open.showApps(items) }
        }

        /** An app opened from Apps started (or didn't). */
        fun launched(ok: Boolean, name: String) {
            val open = current ?: return
            open.runOnUiThread { open.flash(if (ok) "Opening ${name.take(40)}…" else "The laptop couldn't open ${name.take(40)}.") }
        }

        /** A window sent back (or brought here) went, or wouldn't. Only worth a word when it didn't. */
        fun moved(ok: Boolean, back: Boolean) {
            val open = current ?: return
            if (!ok) open.runOnUiThread { open.flash(if (back) "That window wouldn't leave. Move it on the laptop." else "That window wouldn't come over. Move it on the laptop.") }
        }

        /** The laptop stopped (or couldn't start): close the screen with a word why. */
        fun stopFromLaptop(why: String?) {
            pendingKey = null
            val open = current ?: return
            open.runOnUiThread {
                if (why.isNullOrEmpty()) open.finish() else open.say(why)
            }
        }

        private fun notifyOffer(c: Context) {
            val nm = c.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Second screen", NotificationManager.IMPORTANCE_HIGH))
            val open = PendingIntent.getActivity(c, 42, Intent(c, ScreenActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val n = Notification.Builder(c, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle("Use as second screen")
                .setContentText("Your laptop is ready to extend onto this phone. Tap to start.")
                .setContentIntent(open)
                .setAutoCancel(true)
                .setTimeoutAfter(60_000)
                .build()
            try { nm.notify(NOTIF_ID, n) } catch (e: Exception) {}
            AskCheck.blocked(c, CHANNEL, "screen")
        }
    }

    private val main = Handler(Looper.getMainLooper())
    private lateinit var root: FrameLayout
    private lateinit var stage: FrameLayout          // exactly the laptop display's shape, centred
    private lateinit var image: ImageView            // JPEG pictures (older laptop apps)
    private var surface: SurfaceView? = null         // video
    private lateinit var note: TextView
    private lateinit var bar: LinearLayout
    private lateinit var handle: View
    private lateinit var toastView: TextView
    @Volatile private var running = false
    @Volatile private var server: ServerSocket? = null
    @Volatile private var socket: Socket? = null
    @Volatile private var video: ScreenVideo? = null
    private var frameW = 0
    private var frameH = 0
    private var shown: Bitmap? = null
    private var hinted = false
    private val dp get() = resources.displayMetrics.density
    private fun px(v: Int) = (v * dp).roundToInt()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        current = this
        requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (Build.VERSION.SDK_INT >= 28)
            window.attributes.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES

        root = FrameLayout(this)
        root.setBackgroundColor(Color.BLACK)
        stage = FrameLayout(this)
        image = ImageView(this).apply { scaleType = ImageView.ScaleType.FIT_XY }
        stage.addView(image, FrameLayout.LayoutParams(-1, -1))
        root.addView(stage, FrameLayout.LayoutParams(-1, -1, Gravity.CENTER))
        // the picture keeps the laptop display's shape, as big as fits
        root.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> fitStage() }

        note = TextView(this).apply {
            setTextColor(Color.WHITE); textSize = 15f; gravity = Gravity.CENTER
            setPadding(px(28), px(20), px(28), px(20)); alpha = 0.92f
            background = GradientDrawable().apply { cornerRadius = px(20).toFloat(); setColor(0xE6000000.toInt()) }
            setLineSpacing(0f, 1.15f)
        }
        root.addView(note, FrameLayout.LayoutParams(-2, -2, Gravity.CENTER).also { it.setMargins(px(48), 0, px(48), 0) })

        toastView = TextView(this).apply {
            setTextColor(Color.WHITE); textSize = 14f
            setPadding(px(18), px(10), px(18), px(10))
            background = GradientDrawable().apply { cornerRadius = px(20).toFloat(); setColor(0xE6000000.toInt()); setStroke(px(1), 0x33FFFFFF) }
            visibility = View.GONE
        }
        root.addView(toastView, FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL).also { it.bottomMargin = px(24) })

        buildBar()
        buildSound()
        buildKeyboard()

        setContentView(root)
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_NOTHING)
        if (Build.VERSION.SDK_INT >= 30) window.setDecorFitsSystemWindows(false) // the keyboard's size reaches this screen
        if (Build.VERSION.SDK_INT >= 30) root.setOnApplyWindowInsetsListener { _, insets ->
            val h = insets.getInsets(WindowInsets.Type.ime()).bottom
            if (h != imeH) { imeH = h; fitStage() }
            // put away with its own arrow or a back swipe: the Keyboard button opens it again
            val up = insets.isVisible(WindowInsets.Type.ime())
            if (!up && imeUp) typing = false
            imeUp = up
            keyboardMoved()
            insets
        }
        stage.setOnTouchListener { _, ev -> onTouch(ev); true }
        hideBars()
        try { getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
        begin()
    }

    /** How much of the screen the keyboard covers (0 when it's down). */
    private var imeH = 0
    private var imeUp = false
    private lateinit var hideKeys: TextView
    private var railAway = false

    /** A full-size keyboard covers the rail and its Keyboard button: a button just above it puts it away. */
    private fun keyboardMoved() {
        // before Android 11 the keyboard's size isn't told: the button goes to the top instead
        val full = typing && (imeH > 0 || Build.VERSION.SDK_INT < 30)
        hideKeys.visibility = if (full && panel == null) View.VISIBLE else View.GONE
        if (full) (hideKeys.layoutParams as FrameLayout.LayoutParams).let {
            val grav = (if (imeH > 0) Gravity.BOTTOM else Gravity.TOP) or (if (railLeft) Gravity.START else Gravity.END)
            val below = if (imeH > 0) imeH + px(12) else 0
            if (it.gravity != grav || it.bottomMargin != below) { it.gravity = grav; it.bottomMargin = below; hideKeys.layoutParams = it }
        }
        if (full == railAway) return
        railAway = full
        if (full) {
            main.removeCallbacks(tuckBar)
            bar.animate().cancel()
            bar.visibility = View.GONE
            handleHit.visibility = View.GONE
        } else if (panel == null) setBar(true)
    }

    private fun fitStage() {
        val vw = root.width; val vh = root.height - imeH
        val fw = if (frameW > 0) frameW else offerW
        val fh = if (frameH > 0) frameH else offerH
        if (vw <= 0 || vh <= 0 || fw <= 0 || fh <= 0) return
        val scale = minOf(vw.toFloat() / fw, vh.toFloat() / fh)
        val w = (fw * scale).roundToInt(); val h = (fh * scale).roundToInt()
        val lp = stage.layoutParams as FrameLayout.LayoutParams
        // above the keyboard while typing, so the whole laptop screen stays in sight
        val grav = if (imeH > 0) Gravity.TOP or Gravity.CENTER_HORIZONTAL else Gravity.CENTER
        if (lp.width != w || lp.height != h || lp.gravity != grav) {
            lp.width = w; lp.height = h; lp.gravity = grav
            stage.post { stage.layoutParams = lp }
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideBars()
    }

    private fun hideBars() {
        if (Build.VERSION.SDK_INT >= 30) {
            window.insetsController?.let {
                it.hide(WindowInsets.Type.systemBars())
                it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility = (View.SYSTEM_UI_FLAG_FULLSCREEN or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY)
        }
    }

    fun say(text: String) {
        note.text = text
        note.visibility = View.VISIBLE
        note.alpha = 0.92f
    }

    private val hideToast = Runnable { toastView.animate().alpha(0f).setDuration(250).withEndAction { toastView.visibility = View.GONE }.start() }

    /** A short line at the bottom that goes away by itself. */
    fun flash(text: String) {
        toastView.text = text
        toastView.alpha = 0f
        toastView.visibility = View.VISIBLE
        toastView.animate().alpha(1f).setDuration(150).start()
        main.removeCallbacks(hideToast)
        main.postDelayed(hideToast, 2600)
    }

    // ------------------------------------------------------------ the bar

    // not while something of the rail's is open: the sound card, a panel, the keyboard
    private val tuckBar = Runnable { if (panel == null && !typing && soundPanel.visibility != View.VISIBLE) setBar(false) }

    /**
     * The controls: a slim rail down the right edge (a landscape screen has room at its sides,
     * and it's where a thumb rests). It tucks itself away into a small handle on that edge.
     */
    private fun buildBar() {
        bar = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
            setPadding(px(6), px(8), px(6), px(8))
            background = GradientDrawable().apply { cornerRadius = px(32).toFloat(); setColor(0xEB0E0E0E.toInt()); setStroke(px(1), 0x2EFFFFFF) }
            isClickable = true // a near miss mustn't reach the laptop
            elevation = px(8).toFloat()
        }
        fun add(label: String, icon: Int, danger: Boolean = false, tap: () -> Unit): TextView {
            val b = railButton(label, icon, danger, tap)
            bar.addView(b, LinearLayout.LayoutParams(px(68), px(62)).also { it.topMargin = px(2) })
            return b
        }
        bar.addView(grip(), LinearLayout.LayoutParams(px(68), px(26)))
        add("Apps", R.drawable.ic_grid) { askApps() }
        add("Windows", R.drawable.ic_monitor) { askWindows() }
        add("Keyboard", R.drawable.ic_chat) { toggleKeyboard() }
        soundPill = add("Sound", R.drawable.ic_speaker) { soundTapped() }.apply { visibility = View.GONE }
        bar.addView(View(this).apply { setBackgroundColor(0x22FFFFFF) }, LinearLayout.LayoutParams(px(36), px(1)).also { it.topMargin = px(6); it.bottomMargin = px(6) })
        add("Stop", R.drawable.ic_power, danger = true) { finish() }
        root.addView(bar, FrameLayout.LayoutParams(-2, -2, Gravity.TOP or Gravity.START))

        // tucked away: a small handle on the right edge, a tap brings the rail back
        handle = View(this).apply {
            background = GradientDrawable().apply { cornerRadius = px(3).toFloat(); setColor(0xE6FFFFFF.toInt()); setStroke(px(1), 0x99000000.toInt()) }
            alpha = 0f
        }
        val handleHit = FrameLayout(this).apply {
            addView(handle, FrameLayout.LayoutParams(px(5), px(56), Gravity.CENTER))
            setOnClickListener { setBar(true) }
            contentDescription = "Show controls"
        }
        root.addView(handleHit, FrameLayout.LayoutParams(px(36), px(150), Gravity.TOP or Gravity.START))
        // Android's back swipe also starts at this edge: keep this strip for the handle
        if (Build.VERSION.SDK_INT >= 29) handleHit.addOnLayoutChangeListener { v, l, t, r, b, _, _, _, _ ->
            v.systemGestureExclusionRects = listOf(android.graphics.Rect(0, 0, r - l, b - t))
        }
        handleHit.visibility = View.GONE
        this.handleHit = handleHit
        val ui = getSharedPreferences("ui", MODE_PRIVATE)
        railLeft = ui.getBoolean("railLeft", false)
        railY = ui.getFloat("railY", 0.5f).coerceIn(0f, 1f)
        root.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> if (!railDragging) placeRail() }
        setBar(true)
    }

    // ------------------------------------------------------------ moving the rail

    /** Which side, and how far down (0 top, 1 bottom) its middle sits. Kept for next time. */
    private var railLeft = false
    private var railY = 0.5f
    private var railDragging = false
    private val edge get() = px(14)

    /** Puts the rail, its handle and the sound card where they belong. */
    private fun placeRail() {
        if (root.width == 0 || bar.height == 0) { bar.post { if (bar.height > 0 && root.width > 0) placeRail() }; return }
        val top = px(8); val room = (root.height - bar.height - 2 * top).coerceAtLeast(0)
        val y = top + (room * railY).toInt()
        val x = if (railLeft) edge else root.width - bar.width - edge
        (bar.layoutParams as FrameLayout.LayoutParams).let { if (it.leftMargin != x || it.topMargin != y) { it.leftMargin = x; it.topMargin = y; bar.layoutParams = it } }
        val mid = y + bar.height / 2
        (handleHit.layoutParams as FrameLayout.LayoutParams).let {
            val hx = if (railLeft) px(2) else root.width - px(36) - px(2)
            val hy = (mid - px(75)).coerceIn(0, (root.height - px(150)).coerceAtLeast(0))
            if (it.leftMargin != hx || it.topMargin != hy) { it.leftMargin = hx; it.topMargin = hy; handleHit.layoutParams = it }
        }
        (soundPanel.layoutParams as FrameLayout.LayoutParams).let {
            val w = px(320); val h = soundPanel.height.takeIf { v -> v > 0 } ?: px(170)
            val sx = if (railLeft) x + bar.width + px(10) else x - w - px(10)
            val sy = (mid - h / 2).coerceIn(top, (root.height - h - top).coerceAtLeast(top))
            if (it.leftMargin != sx || it.topMargin != sy) { it.leftMargin = sx; it.topMargin = sy; soundPanel.layoutParams = it }
        }
    }

    /** Six dots at the top of the rail: drag them to move it, anywhere; it settles on the nearer side. */
    @android.annotation.SuppressLint("ClickableViewAccessibility")
    private fun grip(): View = object : View(this) {
        val dot = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG).apply { color = 0x88FFFFFF.toInt() }
        override fun onDraw(c: android.graphics.Canvas) {
            val cx = width / 2f; val cy = height / 2f + px(2); val step = px(6).toFloat()
            for (i in -1..1) for (j in 0..1) c.drawCircle(cx + i * step, cy + (j - 0.5f) * step, px(1.6f), dot)
        }
    }.apply {
        contentDescription = "Move the controls. Drag to place them; they settle on the nearer side."
        var dx = 0f; var dy = 0f
        setOnTouchListener { _, e ->
            val lp = bar.layoutParams as FrameLayout.LayoutParams
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    railDragging = true
                    main.removeCallbacks(tuckBar)
                    dx = e.rawX - lp.leftMargin; dy = e.rawY - lp.topMargin
                    bar.animate().scaleX(1.04f).scaleY(1.04f).setDuration(120).start()
                    if (soundPanel.visibility == View.VISIBLE) hideSoundPanel.run()
                }
                MotionEvent.ACTION_MOVE -> {
                    lp.leftMargin = (e.rawX - dx).toInt().coerceIn(0, (root.width - bar.width).coerceAtLeast(0))
                    lp.topMargin = (e.rawY - dy).toInt().coerceIn(0, (root.height - bar.height).coerceAtLeast(0))
                    bar.layoutParams = lp
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    railDragging = false
                    bar.animate().scaleX(1f).scaleY(1f).setDuration(120).start()
                    railLeft = lp.leftMargin + bar.width / 2 < root.width / 2
                    val top = px(8); val room = (root.height - bar.height - 2 * top).coerceAtLeast(1)
                    railY = ((lp.topMargin - top).toFloat() / room).coerceIn(0f, 1f)
                    getSharedPreferences("ui", MODE_PRIVATE).edit().putBoolean("railLeft", railLeft).putFloat("railY", railY).apply()
                    // glide to the side it's nearer
                    val from = lp.leftMargin
                    val to = if (railLeft) edge else root.width - bar.width - edge
                    android.animation.ValueAnimator.ofInt(from, to).apply {
                        duration = 180
                        addUpdateListener { a -> lp.leftMargin = a.animatedValue as Int; bar.layoutParams = lp }
                        doOnEndSafe { placeRail() }
                        start()
                    }
                    barTouched()
                    performHapticFeedback(android.view.HapticFeedbackConstants.CONTEXT_CLICK)
                }
            }
            true
        }
    }

    private fun android.animation.ValueAnimator.doOnEndSafe(run: () -> Unit) = addListener(object : android.animation.AnimatorListenerAdapter() {
        override fun onAnimationEnd(a: android.animation.Animator) = run()
    })

    private fun px(v: Float) = v * dp

    private lateinit var handleHit: View

    private fun setBar(show: Boolean) {
        main.removeCallbacks(tuckBar)
        if (railAway) return
        if (show) {
            handleHit.visibility = View.GONE
            bar.visibility = View.VISIBLE
            bar.animate().alpha(1f).translationX(0f).setDuration(180).start()
            main.postDelayed(tuckBar, 4500)
        } else {
            if (soundPanel.visibility == View.VISIBLE && !soundDragging) hideSoundPanel.run()
            bar.animate().alpha(0f).translationX((if (railLeft) -px(24) else px(24)).toFloat()).setDuration(220).withEndAction {
                bar.visibility = View.GONE
                if (railAway) return@withEndAction
                handleHit.visibility = View.VISIBLE
                handle.animate().alpha(1f).setDuration(200).start()
            }.start()
        }
    }

    /** A rail button: the icon, its name under it. */
    private fun railButton(label: String, icon: Int, danger: Boolean, tap: () -> Unit) = TextView(this).apply {
        text = label
        val colour = if (danger) 0xFFFF4D4D.toInt() else Color.WHITE
        setTextColor(colour)
        textSize = 11f
        gravity = Gravity.CENTER
        maxLines = 1
        setPadding(0, px(8), 0, px(6))
        val d = getDrawable(icon)?.mutate()
        d?.setTint(colour)
        d?.setBounds(0, 0, px(22), px(22))
        setCompoundDrawables(null, d, null, null)
        compoundDrawablePadding = px(5)
        background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), GradientDrawable().apply { cornerRadius = px(20).toFloat(); setColor(0x00000000) },
            GradientDrawable().apply { cornerRadius = px(20).toFloat(); setColor(Color.WHITE) })
        contentDescription = label
        setOnClickListener { barTouched(); tap() }
    }

    /** Something on the bar was used: keep it up a little longer. */
    private fun barTouched() { main.removeCallbacks(tuckBar); main.postDelayed(tuckBar, 4500) }

    private fun barButton(label: String, icon: Int, danger: Boolean, tap: () -> Unit) = TextView(this).apply {
        text = label
        setTextColor(if (danger) 0xFFFF4D4D.toInt() else Color.WHITE)
        textSize = 14f
        gravity = Gravity.CENTER_VERTICAL
        setPadding(px(14), 0, px(16), 0)
        val d = if (icon == 0) null else getDrawable(icon)?.mutate()
        d?.setTint(if (danger) 0xFFFF4D4D.toInt() else Color.WHITE)
        d?.setBounds(0, 0, px(18), px(18))
        setCompoundDrawables(d, null, null, null)
        compoundDrawablePadding = px(8)
        background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), GradientDrawable().apply { cornerRadius = px(22).toFloat(); setColor(0x00000000) },
            GradientDrawable().apply { cornerRadius = px(22).toFloat(); setColor(Color.WHITE) })
        contentDescription = label
        setOnClickListener { barTouched(); tap() }
    }

    // ------------------------------------------------------------ side panel (Apps, Windows)

    private var panel: View? = null

    private fun closePanel() {
        val p = panel ?: return
        panel = null
        hideIme(p)
        p.animate().translationX(p.width.toFloat()).alpha(0f).setDuration(200).withEndAction { root.removeView(p) }.start()
        root.findViewWithTag<View>("scrim")?.let { s -> s.animate().alpha(0f).setDuration(200).withEndAction { root.removeView(s) }.start() }
        main.postDelayed(tuckBar, 1500)
    }

    /** A dark panel from the right edge, over a dimmed screen (a tap outside closes it). */
    private fun openPanel(title: String, sub: String, body: View, top: View? = null) {
        closePanelNow()
        main.removeCallbacks(tuckBar)
        if (bar.visibility == View.VISIBLE) setBar(false)
        val scrim = View(this).apply { setBackgroundColor(0x66000000); tag = "scrim"; alpha = 0f; setOnClickListener { closePanel() } }
        root.addView(scrim, FrameLayout.LayoutParams(-1, -1))
        scrim.animate().alpha(1f).setDuration(200).start()
        val p = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(px(20), px(20), px(20), px(8))
            background = GradientDrawable().apply {
                cornerRadii = floatArrayOf(px(26).toFloat(), px(26).toFloat(), 0f, 0f, 0f, 0f, px(26).toFloat(), px(26).toFloat())
                setColor(0xF5111111.toInt()); setStroke(px(1), 0x22FFFFFF)
            }
            isClickable = true
            elevation = px(16).toFloat()
        }
        val head = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        val words = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        words.addView(TextView(this).apply { text = title; setTextColor(Color.WHITE); textSize = 20f; typeface = android.graphics.Typeface.DEFAULT_BOLD })
        words.addView(TextView(this).apply { text = sub; setTextColor(0x99FFFFFF.toInt()); textSize = 13f })
        head.addView(words, LinearLayout.LayoutParams(0, -2, 1f))
        head.addView(barButton("Close", 0, false) { closePanel() }, LinearLayout.LayoutParams(-2, px(40)))
        p.addView(head)
        if (top != null) p.addView(top, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = px(14) })
        p.addView(body, LinearLayout.LayoutParams(-1, 0, 1f).also { it.topMargin = px(12) })
        val width = minOf(px(420), (root.width * 0.62f).toInt()).coerceAtLeast(px(300))
        root.addView(p, FrameLayout.LayoutParams(width, -1, Gravity.END))
        p.translationX = width.toFloat()
        p.animate().translationX(0f).setDuration(240).setInterpolator(android.view.animation.DecelerateInterpolator(2f)).start()
        panel = p
    }

    private fun hideIme(from: View) {
        if (typing) return // the Keyboard button's own typing stays
        getSystemService(InputMethodManager::class.java).hideSoftInputFromWindow(from.windowToken, 0)
        from.findFocus()?.clearFocus()
    }

    private fun closePanelNow() {
        panel?.let { hideIme(it); root.removeView(it) }
        panel = null
        root.findViewWithTag<View>("scrim")?.let { root.removeView(it) }
    }

    private fun loading(text: String) = TextView(this).apply { this.text = text; setTextColor(0x99FFFFFF.toInt()); textSize = 14f; gravity = Gravity.CENTER }

    private fun icon(b64: String): Bitmap? = try {
        ShotsActivity.decode(b64, 400_000, 256)
    } catch (e: Exception) { null }

    // ---- Apps

    private data class AppItem(val id: Int, val name: String, val icon: Bitmap?)
    private var appItems: List<AppItem>? = null

    private fun askApps() {
        if (!running) { flash("The second screen isn't on yet."); return }
        val cached = appItems
        if (cached != null) { appsPanel(cached); return }
        openPanel("Apps", "Opens on this screen", loading("Getting the laptop's apps…"))
        LinkService.instance?.send(JSONObject().put("t", "screen_apps"))
    }

    fun showApps(items: JSONArray) {
        if (isFinishing) return
        val list = ArrayList<AppItem>()
        for (i in 0 until minOf(items.length(), 400)) {
            val o = items.optJSONObject(i) ?: continue
            list += AppItem(o.optInt("id"), o.optString("name").take(80), icon(o.optString("icon")))
        }
        appItems = list
        if (panel != null) appsPanel(list)
    }

    private fun appsPanel(all: List<AppItem>) {
        var shownList = all
        val grid = GridView(this).apply {
            numColumns = GridView.AUTO_FIT
            columnWidth = px(92)
            verticalSpacing = px(6)
            horizontalSpacing = px(6)
            stretchMode = GridView.STRETCH_COLUMN_WIDTH
            selector = android.graphics.drawable.ColorDrawable(0)
            isVerticalScrollBarEnabled = false
        }
        val adapter = object : BaseAdapter() {
            override fun getCount() = shownList.size
            override fun getItem(p: Int) = shownList[p]
            override fun getItemId(p: Int) = shownList[p].id.toLong()
            override fun getView(p: Int, convert: View?, parent: ViewGroup?): View {
                val cell = (convert as? LinearLayout) ?: LinearLayout(this@ScreenActivity).apply {
                    orientation = LinearLayout.VERTICAL
                    gravity = Gravity.CENTER_HORIZONTAL
                    setPadding(px(4), px(10), px(4), px(8))
                    background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), null, GradientDrawable().apply { cornerRadius = px(16).toFloat(); setColor(Color.WHITE) })
                    addView(ImageView(this@ScreenActivity), LinearLayout.LayoutParams(px(40), px(40)))
                    addView(TextView(this@ScreenActivity).apply {
                        setTextColor(0xE6FFFFFF.toInt()); textSize = 12f; gravity = Gravity.CENTER; maxLines = 2
                        ellipsize = android.text.TextUtils.TruncateAt.END
                    }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = px(6) })
                }
                val a = shownList[p]
                val img = cell.getChildAt(0) as ImageView
                if (a.icon != null) img.setImageBitmap(a.icon) else { img.setImageResource(R.drawable.ic_grid); img.imageTintList = ColorStateList.valueOf(0x88FFFFFF.toInt()) }
                if (a.icon != null) img.imageTintList = null
                (cell.getChildAt(1) as TextView).text = a.name
                cell.contentDescription = "Open " + a.name
                return cell
            }
        }
        grid.adapter = adapter
        grid.setOnItemClickListener { _, _, p, _ ->
            val a = shownList[p]
            LinkService.instance?.send(JSONObject().put("t", "screen_launch").put("id", a.id))
            closePanel()
            flash("Opening ${a.name}…")
        }
        val search = EditText(this).apply {
            hint = "Search ${all.size} apps"
            setHintTextColor(0x66FFFFFF); setTextColor(Color.WHITE); textSize = 15f
            setSingleLine(); imeOptions = EditorInfo.IME_ACTION_SEARCH or EditorInfo.IME_FLAG_NO_EXTRACT_UI
            setPadding(px(16), px(10), px(16), px(10))
            background = GradientDrawable().apply { cornerRadius = px(20).toFloat(); setColor(0x1AFFFFFF) }
            addTextChangedListener(object : TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
                override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
                override fun afterTextChanged(s: Editable?) {
                    val q = s?.toString()?.trim().orEmpty()
                    shownList = if (q.isEmpty()) all else all.filter { it.name.contains(q, ignoreCase = true) }
                        .sortedBy { if (it.name.startsWith(q, ignoreCase = true)) 0 else 1 }
                    adapter.notifyDataSetChanged()
                }
            })
            setOnEditorActionListener { _, _, ev ->
                // a hardware Enter reports both down and up: act once
                if ((ev == null || ev.action == KeyEvent.ACTION_DOWN) && shownList.isNotEmpty() && panel != null) grid.performItemClick(grid, 0, 0)
                true
            }
        }
        openPanel("Apps", "Tap one to open it on this screen", grid, search)
    }

    // ---- Windows

    private fun askWindows() {
        if (!running) { flash("The second screen isn't on yet."); return }
        openPanel("Windows", "Open on the laptop", loading("Getting the laptop's windows…"))
        LinkService.instance?.send(JSONObject().put("t", "screen_windows"))
    }

    /** The laptop's windows: tap one to bring it here (or, if it's here, send it back). */
    fun showWindows(items: JSONArray) {
        if (isFinishing) return
        data class Win(val id: Long, val title: String, val here: Boolean, val icon: Bitmap?)
        val wins = ArrayList<Win>()
        for (i in 0 until minOf(items.length(), 40)) {
            val o = items.optJSONObject(i) ?: continue
            wins += Win(o.optLong("id"), o.optString("title").take(80), o.optBoolean("here"), icon(o.optString("icon")))
        }
        val here = wins.filter { it.here }; val there = wins.filter { !it.here }
        val ordered = here + there
        val list = ListView(this).apply {
            divider = null; dividerHeight = 0; selector = android.graphics.drawable.ColorDrawable(0); isVerticalScrollBarEnabled = false
        }
        list.adapter = object : BaseAdapter() {
            override fun getCount() = ordered.size
            override fun getItem(p: Int) = ordered[p]
            override fun getItemId(p: Int) = ordered[p].id
            override fun getView(p: Int, convert: View?, parent: ViewGroup?): View {
                val row = (convert as? LinearLayout) ?: LinearLayout(this@ScreenActivity).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                    setPadding(px(12), px(10), px(12), px(10))
                    background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), null, GradientDrawable().apply { cornerRadius = px(16).toFloat(); setColor(Color.WHITE) })
                    addView(ImageView(this@ScreenActivity), LinearLayout.LayoutParams(px(30), px(30)).also { it.marginEnd = px(14) })
                    addView(TextView(this@ScreenActivity).apply { setTextColor(Color.WHITE); textSize = 14f; maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END },
                        LinearLayout.LayoutParams(0, -2, 1f))
                    addView(TextView(this@ScreenActivity).apply { textSize = 12f; setPadding(px(10), px(4), px(10), px(4)) },
                        LinearLayout.LayoutParams(-2, -2).also { it.marginStart = px(10) })
                }
                val w = ordered[p]
                val img = row.getChildAt(0) as ImageView
                if (w.icon != null) { img.setImageBitmap(w.icon); img.imageTintList = null }
                else { img.setImageResource(R.drawable.ic_monitor); img.imageTintList = ColorStateList.valueOf(0x88FFFFFF.toInt()) }
                (row.getChildAt(1) as TextView).text = w.title
                (row.getChildAt(2) as TextView).apply {
                    text = if (w.here) "Here" else "Bring here"
                    setTextColor(if (w.here) Color.BLACK else Color.WHITE)
                    background = GradientDrawable().apply { cornerRadius = px(12).toFloat(); if (w.here) setColor(Color.WHITE) else setStroke(px(1), 0x55FFFFFF) }
                }
                row.contentDescription = w.title + if (w.here) ", on this screen. Tap to send it back to the laptop." else ". Tap to bring it here."
                return row
            }
        }
        list.setOnItemClickListener { _, _, p, _ ->
            val w = ordered[p]
            LinkService.instance?.send(JSONObject().put("t", "screen_move").put("id", w.id).put("back", w.here))
            closePanel()
            if (w.here && typing) toggleKeyboard() // what's typed would follow the app to the laptop, out of sight
            flash(if (w.here) "Sent back to the laptop" else "Bringing it here…")
        }
        val sub = when {
            wins.isEmpty() -> "Nothing open on the laptop"
            here.isEmpty() -> "${wins.size} open on the laptop"
            else -> "${here.size} here, ${there.size} on the laptop"
        }
        openPanel("Windows", sub, if (wins.isEmpty()) loading("Open something from Apps, and it appears right here.") else list)
    }

    // ------------------------------------------------------------ keyboard

    private val SENTINEL = "​" // one invisible character, so a backspace on "empty" still shows up
    private lateinit var keys: EditText
    private var typing = false

    private fun buildKeyboard() {
        keys = object : EditText(this) {
            override fun onKeyPreIme(code: Int, ev: KeyEvent): Boolean {
                // before Android 11, back puts the keyboard away without a word to this screen
                if (code == KeyEvent.KEYCODE_BACK && ev.action == KeyEvent.ACTION_UP && typing && Build.VERSION.SDK_INT < 30) { typing = false; keyboardMoved() }
                return super.onKeyPreIme(code, ev)
            }
        }.apply {
            setText(SENTINEL); setSelection(SENTINEL.length)
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS or InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
            imeOptions = EditorInfo.IME_FLAG_NO_EXTRACT_UI or EditorInfo.IME_FLAG_NO_FULLSCREEN or EditorInfo.IME_ACTION_NONE
            alpha = 0f
            isCursorVisible = false
            setOnEditorActionListener { _, _, _ -> pad(JSONObject().put("t", "key").put("k", "enter")); true }
            setOnKeyListener { _, code, ev ->
                if (ev.action != KeyEvent.ACTION_DOWN) return@setOnKeyListener false
                when (code) {
                    KeyEvent.KEYCODE_ENTER -> { pad(JSONObject().put("t", "key").put("k", "enter")); true }
                    KeyEvent.KEYCODE_DEL -> { if (text.toString() == SENTINEL) { pad(JSONObject().put("t", "key").put("k", "backspace")); true } else false }
                    else -> false
                }
            }
        }
        keys.addTextChangedListener(object : TextWatcher {
            private var busy = false
            override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun afterTextChanged(s: Editable?) {
                if (busy || s == null) return
                val t = s.toString()
                if (t == SENTINEL) return
                if (!t.contains(SENTINEL)) pad(JSONObject().put("t", "key").put("k", "backspace")) // the invisible character was deleted
                else {
                    // the cursor can land before the invisible character: what's typed is everything else
                    val parts = t.replace(SENTINEL, "").split('\n')
                    parts.forEachIndexed { i, part ->
                        for (piece in part.chunked(500)) if (piece.isNotEmpty()) pad(JSONObject().put("t", "type").put("text", piece))
                        if (i < parts.size - 1) pad(JSONObject().put("t", "key").put("k", "enter"))
                    }
                }
                busy = true
                s.replace(0, s.length, SENTINEL)
                keys.setSelection(SENTINEL.length)
                busy = false
            }
        })
        root.addView(keys, FrameLayout.LayoutParams(px(2), px(2), Gravity.BOTTOM or Gravity.START))
        hideKeys = TextView(this).apply {
            text = "Hide keyboard"
            setTextColor(Color.WHITE); textSize = 14f; gravity = Gravity.CENTER
            setPadding(px(18), 0, px(18), 0)
            background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF),
                GradientDrawable().apply { cornerRadius = px(24).toFloat(); setColor(0xF5111111.toInt()); setStroke(px(1), 0x55FFFFFF) }, null)
            elevation = px(8).toFloat()
            visibility = View.GONE
            setOnClickListener { if (typing) toggleKeyboard() }
        }
        root.addView(hideKeys, FrameLayout.LayoutParams(-2, px(48), Gravity.BOTTOM or Gravity.END).also { it.setMargins(px(14), px(12), px(14), 0) })
    }

    private fun pad(o: JSONObject) {
        val svc = LinkService.instance ?: return
        svc.sendPad(o)
    }

    private fun toggleKeyboard() {
        val imm = getSystemService(InputMethodManager::class.java)
        if (typing) {
            if (Build.VERSION.SDK_INT >= 30) window.insetsController?.hide(WindowInsets.Type.ime())
            imm.hideSoftInputFromWindow(keys.windowToken, 0)
            typing = false
            keyboardMoved()
            barTouched()
            return
        }
        typing = true
        main.removeCallbacks(tuckBar)
        keys.isFocusableInTouchMode = true
        keys.requestFocus()
        keys.post {
            if (Build.VERSION.SDK_INT >= 30) window.insetsController?.show(WindowInsets.Type.ime())
            else imm.showSoftInput(keys, InputMethodManager.SHOW_FORCED)
            keyboardMoved()
        }
        flash("Type here: it goes to what's selected on this screen")
    }

    // ------------------------------------------------------------ the stream

    /** Start with the key the laptop sent, or ask the laptop for one. */
    fun begin() {
        if (running) return
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) { say("The laptop isn't linked. Open Nyx on the laptop, then try again."); return }
        if (!LinkService.onNetwork) { say("The second screen needs the Wi-Fi link. Put both on the same Wi-Fi."); return }
        val key = pendingKey
        if (key == null) {
            say("Asking the laptop…")
            svc.send(JSONObject().put("t", "screen_request"))
            return
        }
        pendingKey = null
        running = true
        say("Connecting…")
        fitStage()
        if (videoOffer) startVideo(key) else Thread { receive(key, null) }.start()
    }

    /** Video goes straight to a surface: made first, then the laptop is told where to send. */
    private fun startVideo(key: ByteArray) {
        val sv = SurfaceView(this)
        surface = sv
        stage.addView(sv, 0, FrameLayout.LayoutParams(-1, -1))
        image.visibility = View.GONE
        sv.holder.addCallback(object : SurfaceHolder.Callback {
            override fun surfaceCreated(h: SurfaceHolder) {
                if (video != null || !running) return
                val v = ScreenVideo(h.surface, if (offerW > 0) offerW else 1280, if (offerH > 0) offerH else 720)
                v.onFirstPicture = { main.post { firstPicture() } }
                video = v
                Thread { receive(key, v) }.start()
            }
            override fun surfaceChanged(h: SurfaceHolder, f: Int, w: Int, hh: Int) {}
            override fun surfaceDestroyed(h: SurfaceHolder) { video?.close() }
        })
    }

    private fun receive(key: ByteArray, v: ScreenVideo?) {
        try {
            val ss = ServerSocket(0)
            server = ss
            ss.soTimeout = 15_000
            val ready = JSONObject().put("t", "screen_ready").put("port", ss.localPort)
            if (v != null) ready.put("video", "h264")
            LinkService.instance?.send(ready)
            val s = ss.accept()
            try { ss.close() } catch (e: Exception) {}
            socket = s
            s.tcpNoDelay = true
            s.receiveBufferSize = 1 shl 20
            s.soTimeout = 10_000 // the laptop sends at least every 2 s
            val input = DataInputStream(s.getInputStream().buffered(1 shl 16))
            val spec = SecretKeySpec(key, "AES")
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            val opts = BitmapFactory.Options()
            var lastCounter = 0L
            while (running) {
                val len = input.readInt()
                if (len < 12 + 16 || len > MAX_FRAME) break
                val buf = ByteArray(len)
                input.readFully(buf)
                // nonces count up: a replayed or reordered message is dropped
                var counter = 0L
                for (i in 4 until 12) counter = (counter shl 8) or (buf[i].toLong() and 0xff)
                if (counter <= lastCounter) continue
                cipher.init(Cipher.DECRYPT_MODE, spec, GCMParameterSpec(128, buf, 0, 12))
                val plain = try { cipher.doFinal(buf, 12, len - 12) } catch (e: Exception) { break } // tampered: stop
                lastCounter = counter
                if (v != null) {
                    if (plain.isEmpty() || plain[0].toInt() != 1) continue // "still here"
                    if (!v.push(plain.copyOfRange(1, plain.size))) break
                    continue
                }
                opts.inJustDecodeBounds = true
                BitmapFactory.decodeByteArray(plain, 0, plain.size, opts)
                if (opts.outWidth !in 1..8192 || opts.outHeight !in 1..8192) continue // not a screen
                opts.inJustDecodeBounds = false
                val bmp = BitmapFactory.decodeByteArray(plain, 0, plain.size, opts) ?: continue
                main.post {
                    if (!running) { bmp.recycle(); return@post }
                    val old = shown
                    shown = bmp
                    if (frameW != bmp.width || frameH != bmp.height) { frameW = bmp.width; frameH = bmp.height; fitStage() }
                    image.setImageBitmap(bmp)
                    firstPicture()
                    if (old != null && old !== bmp) old.recycle()
                }
            }
        } catch (e: Exception) {
        } finally {
            val wasRunning = running
            running = false
            try { server?.close() } catch (e: Exception) {}
            try { socket?.close() } catch (e: Exception) {}
            main.post { stopSound(); soundAsked = false; soundPill.visibility = View.GONE }
            main.post { if (wasRunning && !isFinishing) say("The laptop stopped sending. Press Extend to phone on the laptop, or go back.") }
        }
    }

    private fun firstPicture() {
        if (!soundAsked) { // once the picture is here: the laptop only sends sound beside it
            soundAsked = true
            val offered = soundOffer
            soundPill.visibility = if (offered == null) View.GONE else View.VISIBLE
            if (offered == true) startSound()
        }
        if (frameW == 0 && offerW > 0) { frameW = offerW; frameH = offerH; fitStage() }
        if (!hinted) {
            // a new monitor starts empty: say so, or it looks like nothing happened
            hinted = true
            say("This is your laptop's extra screen.\nOpen something from Apps, or bring a window over with Windows.\nUse it like a touchscreen: swipe to scroll, pinch to zoom, hold for right-click.")
            main.postDelayed({ note.animate().alpha(0f).setDuration(400).withEndAction { note.visibility = View.GONE; note.alpha = 0.92f } }, 6000)
        } else if (note.visibility == View.VISIBLE && note.text.startsWith("Connecting")) note.visibility = View.GONE
    }

    // ------------------------------------------------------------ the laptop's sound

    private val audio by lazy { getSystemService(AudioManager::class.java) }
    private lateinit var soundPill: TextView
    private lateinit var mutePill: TextView
    private lateinit var volume: DotSlider
    private lateinit var volumeText: TextView
    private lateinit var soundState: TextView
    private lateinit var soundPanel: LinearLayout
    private var sound: ScreenSound? = null
    private var isMuted = false
    private var soundDragging = false
    private var soundAsked = false
    private var focus: AudioFocusRequest? = null
    private val hideSoundPanel = Runnable {
        soundPanel.animate().alpha(0f).translationX((if (railLeft) -px(16) else px(16)).toFloat()).setDuration(180).withEndAction { soundPanel.visibility = View.GONE; barTouched() }.start()
    }
    private fun maxVol() = audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
    // the phone's volume keys move the dots too
    private val follow = object : Runnable {
        override fun run() {
            if (soundPanel.visibility != View.VISIBLE) return
            if (!soundDragging) showVolume(audio.getStreamVolume(AudioManager.STREAM_MUSIC) * 100 / maxVol())
            main.postDelayed(this, 250)
        }
    }

    private fun showVolume(pct: Int) {
        volume.value = pct
        volumeText.text = if (isMuted) "Muted" else "$pct%"
    }

    /** The laptop's sound, as a card beside the rail: a dot volume slider, Mute and Turn off. */
    private fun buildSound() {
        volumeControlStream = AudioManager.STREAM_MUSIC // the volume keys, even before anything plays
        val head = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        head.addView(ImageView(this).apply {
            setImageResource(R.drawable.ic_speaker); imageTintList = ColorStateList.valueOf(Color.WHITE)
        }, LinearLayout.LayoutParams(px(22), px(22)).also { it.marginEnd = px(12) })
        val words = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        words.addView(TextView(this).apply { text = "Laptop sound"; setTextColor(Color.WHITE); textSize = 16f; typeface = android.graphics.Typeface.DEFAULT_BOLD })
        soundState = TextView(this).apply { setTextColor(0x99FFFFFF.toInt()); textSize = 12f }
        words.addView(soundState)
        head.addView(words, LinearLayout.LayoutParams(0, -2, 1f))
        volumeText = TextView(this).apply { setTextColor(Color.WHITE); textSize = 15f; typeface = android.graphics.Typeface.MONOSPACE }
        head.addView(volumeText)

        volume = DotSlider(this).apply {
            ink = Color.WHITE; off = 0x2EFFFFFF; red = 0xFFEB2F37.toInt()
            contentDescription = "Volume"
            onDrag = { v -> soundDragging = v >= 0; if (v < 0) { panelSoon(); barTouched() } else main.removeCallbacks(hideSoundPanel) }
            onSet = { v ->
                try { audio.setStreamVolume(AudioManager.STREAM_MUSIC, (v * maxVol() + 50) / 100, 0) } catch (e: Exception) {}
                if (v > 0 && isMuted) setMuted(false)
                volumeText.text = "$v%"
            }
        }
        mutePill = cardButton("Mute") { setMuted(!isMuted) }
        val off = cardButton("Turn off") { stopSound(); LinkService.instance?.send(JSONObject().put("t", "screen_audio_stop")) }
        val buttons = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        buttons.addView(mutePill, LinearLayout.LayoutParams(0, px(42), 1f).also { it.marginEnd = px(8) })
        buttons.addView(off, LinearLayout.LayoutParams(0, px(42), 1f))

        soundPanel = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(px(18), px(16), px(18), px(16))
            background = GradientDrawable().apply { cornerRadius = px(26).toFloat(); setColor(0xFF141414.toInt()); setStroke(px(1), 0x2EFFFFFF) }
            isClickable = true
            elevation = px(10).toFloat()
            addView(head)
            addView(volume, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = px(10) })
            addView(buttons, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = px(8) })
            visibility = View.GONE
        }
        // beside the rail, at its height
        root.addView(soundPanel, FrameLayout.LayoutParams(px(320), -2, Gravity.TOP or Gravity.START))
    }

    private fun cardButton(label: String, tap: () -> Unit) = TextView(this).apply {
        text = label
        setTextColor(Color.WHITE); textSize = 14f; gravity = Gravity.CENTER
        background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), GradientDrawable().apply { cornerRadius = px(21).toFloat(); setColor(0x1AFFFFFF) }, null)
        contentDescription = label
        setOnClickListener { tap(); panelSoon(); barTouched() }
    }

    private fun soundTapped() {
        if (sound == null) { startSound(); showSoundPanel() }
        else if (soundPanel.visibility == View.VISIBLE) hideSoundPanel.run()
        else showSoundPanel()
    }

    private fun showSoundPanel() {
        soundPanel.visibility = View.VISIBLE
        soundPanel.alpha = 0f; soundPanel.translationX = (if (railLeft) -px(16) else px(16)).toFloat()
        placeRail()
        soundPanel.animate().alpha(1f).translationX(0f).setDuration(180).start()
        main.removeCallbacks(follow)
        follow.run()
        panelSoon()
    }

    private fun panelSoon() {
        main.removeCallbacks(hideSoundPanel)
        if (!soundDragging) main.postDelayed(hideSoundPanel, 5000)
    }

    private fun setMuted(on: Boolean) {
        isMuted = on
        sound?.muted = on
        showSoundState()
        panelSoon()
    }

    private fun showSoundState() {
        soundPill.text = if (sound == null) "Sound off" else if (isMuted) "Muted" else "Sound"
        mutePill.text = if (isMuted) "Unmute" else "Mute"
        soundState.text = if (sound == null) "Off: it plays on the laptop" else if (isMuted) "Muted here" else "Playing on this phone"
        volume.dim = isMuted || sound == null
        if (::volumeText.isInitialized && isMuted) volumeText.text = "Muted"
    }

    fun startSound() {
        if (sound != null || !running || isFinishing) return
        lateinit var s: ScreenSound
        s = ScreenSound { why -> main.post { if (sound === s) { stopSound(); flash(why) } } }
        isMuted = false
        sound = s
        // pauses the phone's own music, and steps aside for calls
        val f = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build())
            .setOnAudioFocusChangeListener({ change ->
                s.held = change == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT
            }, main).build()
        focus = f
        audio.requestAudioFocus(f)
        s.start()
        showSoundState()
    }

    fun stopSound() {
        sound?.stop()
        sound = null
        focus?.let { audio.abandonAudioFocusRequest(it) }
        focus = null
        isMuted = false
        hideSoundPanel.run()
        showSoundState()
    }

    // ------------------------------------------------------------ touch

    // Every finger goes to the laptop as real touch, so the extra screen behaves like a
    // touchscreen there: swipe to scroll, pinch to zoom, long-press for right-click.
    private val fingers = LinkedHashMap<Int, Pair<Float, Float>>()
    private var lastMove = 0L
    // Windows lets go of a touch it hasn't heard about for a while: keep a still finger alive
    private val keepAlive = object : Runnable {
        override fun run() {
            if (fingers.isEmpty()) return
            sendFingers("move", -1)
            main.postDelayed(this, 100)
        }
    }

    private fun onTouch(ev: MotionEvent) {
        if (frameW == 0 && offerW == 0) return
        if (ev.actionMasked == MotionEvent.ACTION_DOWN && bar.visibility == View.VISIBLE && panel == null && !typing) setBar(false)
        for (i in 0 until ev.pointerCount) fingers[ev.getPointerId(i)] = ev.getX(i) to ev.getY(i)
        when (ev.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                sendFingers("down", ev.getPointerId(ev.actionIndex))
                main.removeCallbacks(keepAlive)
                main.postDelayed(keepAlive, 100)
            }
            MotionEvent.ACTION_MOVE -> {
                // every movement the screen reports (up to 120 a second): drags follow the finger closely
                if (ev.eventTime - lastMove >= 8) { lastMove = ev.eventTime; sendFingers("move", -1) }
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> {
                val id = ev.getPointerId(ev.actionIndex)
                sendFingers("up", id)
                fingers.remove(id)
                if (fingers.isEmpty()) main.removeCallbacks(keepAlive)
            }
            MotionEvent.ACTION_CANCEL -> {
                sendFingers("cancel", -1)
                fingers.clear()
                main.removeCallbacks(keepAlive)
            }
        }
    }

    /** Each finger as [id, x, y], x and y 0..1 across the laptop's picture (the stage is exactly its shape). */
    private fun sendFingers(action: String, changed: Int) {
        val vw = stage.width.toFloat(); val vh = stage.height.toFloat()
        if (vw <= 0 || vh <= 0) return
        val pts = JSONArray()
        for ((id, p) in fingers) {
            if (id !in 0..9) continue
            val x = (p.first / vw).coerceIn(0f, 1f)
            val y = (p.second / vh).coerceIn(0f, 1f)
            pts.put(JSONArray().put(id).put(x.toDouble()).put(y.toDouble()))
        }
        LinkService.instance?.send(JSONObject().put("t", "screen_fingers").put("a", action).put("i", changed).put("p", pts))
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        // back closes what's open first; only then does it end the second screen
        when {
            panel != null -> closePanel()
            typing -> toggleKeyboard()
            // a drag from the screen's edge is also Android's back: once is easily an accident
            running && android.os.SystemClock.uptimeMillis() - backAt > 2500 -> {
                backAt = android.os.SystemClock.uptimeMillis()
                android.widget.Toast.makeText(this, "Back once more ends the second screen", android.widget.Toast.LENGTH_SHORT).show()
            }
            else -> @Suppress("DEPRECATION") super.onBackPressed()
        }
    }

    private var backAt = -10_000L

    /** Left, or the phone locked: Android takes the picture away, so end it properly (the laptop gets its windows back). */
    override fun onStop() {
        super.onStop()
        if (!isChangingConfigurations) finish()
    }

    override fun onDestroy() {
        if (current === this) current = null
        val was = running
        running = false
        try { server?.close() } catch (e: Exception) {}
        try { socket?.close() } catch (e: Exception) {}
        video?.close()
        video = null
        if (was) LinkService.instance?.send(JSONObject().put("t", "screen_stop"))
        shown = null
        stopSound()
        main.removeCallbacksAndMessages(null)
        super.onDestroy()
    }
}
