package com.amak.phonebridge

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import kotlin.math.roundToInt

/** The first time (and again from Settings): what Nyx can do, what Android needs for each, all of it optional but the first. */
class SetupActivity : Activity() {
    private class Step(val icon: Int, val name: String, val why: String, val perms: List<String>, val special: String = "")

    private val steps by lazy {
        listOf(
            Step(R.drawable.ic_wifi, "Link to the laptop", "Nyx stays ready in the background and shows a small notification while it does.",
                listOfNotNull(if (Build.VERSION.SDK_INT >= 31) Manifest.permission.BLUETOOTH_CONNECT else null,
                    if (Build.VERSION.SDK_INT >= 33) Manifest.permission.POST_NOTIFICATIONS else null)),
            Step(R.drawable.ic_bell, "Notifications", "Shows them on the laptop, and lets you dismiss them there.", emptyList(), "notif"),
            Step(R.drawable.ic_phone, "Calls", "See who's calling, answer and dial from the laptop.",
                listOf(Manifest.permission.READ_PHONE_STATE, Manifest.permission.READ_CALL_LOG, Manifest.permission.ANSWER_PHONE_CALLS, Manifest.permission.CALL_PHONE)),
            Step(R.drawable.ic_chat, "Texts", "Read and answer texts on the laptop.",
                listOf(Manifest.permission.READ_SMS, Manifest.permission.SEND_SMS, Manifest.permission.RECEIVE_SMS)),
            Step(R.drawable.ic_person, "Contacts", "Names instead of numbers.", listOf(Manifest.permission.READ_CONTACTS)),
            Step(R.drawable.ic_image, "Photos", "Your albums on the laptop, as small previews.", emptyList(), "photos"),
            Step(R.drawable.ic_power, "Keep Nyx running", "So calls and notifications still reach the laptop when the phone's been idle a while." + makerHint(), emptyList(), "battery"))
    }

    /** Phone makers that stop background apps on their own, on top of Android's battery rules. */
    private fun makerHint(): String = when (Build.MANUFACTURER.lowercase()) {
        "xiaomi", "redmi", "poco" -> " On this phone, also turn on Autostart for Nyx (App info > Autostart) and set Battery saver to No restrictions."
        "oppo", "realme", "oneplus" -> " On this phone, also allow Nyx to auto-launch and run in the background (App info > Battery)."
        "vivo", "iqoo" -> " On this phone, also allow Nyx high background power use (App info > Battery)."
        "samsung" -> " On this phone, also keep Nyx out of Sleeping apps (Settings > Battery > Background usage limits)."
        "huawei", "honor" -> " On this phone, also set Nyx to Manage manually in App launch, with all three switches on."
        else -> ""
    }

    private lateinit var P: MainActivity.Palette
    private lateinit var rows: LinearLayout

    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base)
        val mode = Looks.mode(Looks.get(base), base.resources.configuration.uiMode)
        if (mode != base.resources.configuration.uiMode) applyOverrideConfiguration(Configuration().also { it.uiMode = mode })
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val dark = (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
        P = MainActivity.Palette(dark)
        window.statusBarColor = P.canvas
        window.navigationBarColor = P.canvas
        @Suppress("DEPRECATION")
        window.decorView.systemUiVisibility = if (dark) 0 else View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR
        val page = LinearLayout(this)
        page.orientation = LinearLayout.VERTICAL
        page.setBackgroundColor(P.canvas)
        page.fitsSystemWindows = true
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        col.setPadding(dp(20), dp(28), dp(20), dp(20))
        val logo = DotTextView(this, 6f)
        logo.color = P.ink
        logo.text = "NYX"
        col.addView(logo)
        col.addView(label("Your phone and laptop, as one.", 22f, P.ink, true), lp(22))
        col.addView(label("Allow what you want. You can skip any of these now and change them later.", 14f, P.text2, false), lp(6))
        rows = LinearLayout(this)
        rows.orientation = LinearLayout.VERTICAL
        col.addView(rows, lp(16))
        val sv = ScrollView(this)
        sv.isVerticalScrollBarEnabled = false
        sv.addView(col)
        page.addView(sv, LinearLayout.LayoutParams(-1, 0, 1f))
        val go = label("Continue", 16f, P.onInk, true)
        go.gravity = Gravity.CENTER
        go.background = RippleDrawable(ColorStateList.valueOf(P.text2), shape(P.ink, 28), null)
        go.setOnClickListener {
            // "Link to the laptop" was allowed above: have it on already, not behind one more button
            if (steps.firstOrNull()?.let { s -> done(s) } == true && LinkService.instance == null && Pairing.count(this) == 0) try {
                startForegroundService(Intent(this, LinkService::class.java))
                BridgeRestart.remember(this, true)
            } catch (e: Exception) {}
            finish()
        }
        page.addView(go, LinearLayout.LayoutParams(-1, dp(56)).also { it.setMargins(dp(20), dp(8), dp(20), dp(16)) })
        setContentView(page)
        getSharedPreferences("ui", MODE_PRIVATE).edit().putBoolean("welcomed", true).apply()
    }

    override fun onResume() { super.onResume(); render() }

    private fun has(p: String) = checkSelfPermission(p) == PackageManager.PERMISSION_GRANTED
    private fun done(s: Step) = when (s.special) {
        "notif" -> NotifListener.hasAccess(this)
        "photos" -> PhotoShare.allowed(this)
        "battery" -> try { getSystemService(android.os.PowerManager::class.java).isIgnoringBatteryOptimizations(packageName) } catch (e: Exception) { true }
        else -> s.perms.all { has(it) }
    }

    private val refused = HashSet<Int>()

    private fun render() {
        rows.removeAllViews()
        for ((n, s) in steps.withIndex()) {
            val r = LinearLayout(this)
            r.gravity = Gravity.CENTER_VERTICAL
            r.setPadding(dp(16), dp(14), dp(14), dp(14))
            r.background = shape(P.tile, 22, P.line)
            val i = ImageView(this)
            i.setImageResource(s.icon)
            i.imageTintList = ColorStateList.valueOf(P.ink)
            r.addView(i, LinearLayout.LayoutParams(dp(24), dp(24)))
            val w = LinearLayout(this)
            w.orientation = LinearLayout.VERTICAL
            w.addView(label(s.name, 16f, P.ink, true))
            val locked = n in refused && !done(s) && s.special != "battery" // that one is never "blocked": you just said no
            w.addView(label(if (!locked) s.why else if (Build.VERSION.SDK_INT >= 33)
                "Android blocked it, as it does for apps not from the Play Store. Tap App info, then the ⋮ at the top right, then Allow restricted settings. Come back here and tap Allow again."
                else "Android didn't ask again. Allow it in App info.", 13f, P.text2, false), lp(2))
            r.addView(w, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(14); it.marginEnd = dp(10) })
            if (done(s)) {
                val ok = ImageView(this)
                ok.setImageResource(R.drawable.ic_check)
                ok.imageTintList = ColorStateList.valueOf(P.ok)
                ok.contentDescription = "Allowed"
                r.addView(ok, LinearLayout.LayoutParams(dp(24), dp(24)))
            } else {
                val b = label(if (locked) "App info" else "Allow", 14f, P.onInk, true)
                b.gravity = Gravity.CENTER
                b.setPadding(dp(16), 0, dp(16), 0)
                b.background = RippleDrawable(ColorStateList.valueOf(P.text2), shape(P.ink, 20), null)
                b.contentDescription = b.text.toString() + " " + s.name
                b.setOnClickListener { if (locked) { refused.remove(n); appInfo() } else ask(n, s) } // (back from there, Allow is here again)
                r.addView(b, LinearLayout.LayoutParams(-2, dp(40)))
            }
            rows.addView(r, lp(if (n == 0) 0 else 10))
        }
    }

    private fun ask(n: Int, s: Step) {
        when (s.special) {
            "notif" -> explainThen(
                "Next: Android's notification page",
                "Find Nyx in the list and switch it on. Android will warn that Nyx can read all your notifications: that's how they appear on your laptop. They go only to your own paired laptop, encrypted, never to the internet."
            ) { if (Build.VERSION.SDK_INT >= 33) refused.add(n); startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
            "battery" -> try {
                @android.annotation.SuppressLint("BatteryLife") // Nyx is a companion link: it has to hear the laptop while idle
                val i = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, android.net.Uri.parse("package:$packageName"))
                startActivity(i)
            } catch (e: Exception) {
                try { startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (e2: Exception) { appInfo() }
            }
            "photos" -> requestPermissions(if (Build.VERSION.SDK_INT >= 34)
                arrayOf(PhotoShare.permission(), Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) else arrayOf(PhotoShare.permission()), n)
            else -> requestPermissions(s.perms.toTypedArray(), n)
        }
    }

    override fun onRequestPermissionsResult(code: Int, perms: Array<out String>, results: IntArray) {
        super.onRequestPermissionsResult(code, perms, results)
        val s = steps.getOrNull(code) ?: return
        if (!done(s)) refused.add(code)
        render()
    }

    /** A system page is about to open with a warning: say what to tap there, and why it's fine, first. */
    private fun explainThen(title: String, text: String, go: () -> Unit) {
        android.app.AlertDialog.Builder(this)
            .setTitle(title)
            .setMessage(text)
            .setPositiveButton("Open it") { _, _ -> go() }
            .setNegativeButton("Not now", null)
            .show()
    }

    private fun appInfo() = startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, android.net.Uri.parse("package:$packageName")))

    private fun shape(fill: Int, r: Int, stroke: Int = 0) = GradientDrawable().also {
        it.setColor(fill); it.cornerRadius = dp(r).toFloat()
        if (stroke != 0) it.setStroke(dp(1), stroke)
    }

    private fun lp(top: Int) = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(top) }

    private fun label(s: String, size: Float, color: Int, bold: Boolean) = TextView(this).also {
        it.text = s
        it.textSize = size
        it.setTextColor(color)
        it.typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
        it.setLineSpacing(0f, 1.15f)
    }
}
