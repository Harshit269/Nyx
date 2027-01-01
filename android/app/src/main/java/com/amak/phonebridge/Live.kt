package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import org.json.JSONObject

/**
 * Live updates: what's going on between the phone and the laptop, as a small chip in the status
 * bar (Android 16 and later) that opens into a card on the lock screen and in the shade. A file
 * on its way, the laptop's timer, the phone ringing, the screen or sound shared. On older Android
 * the same things show as ordinary ongoing notifications.
 *
 * Each kind can be switched off, and the chip's colour, its words and the progress bar's look are
 * yours to choose (Settings > Live updates).
 */
object Live {
    const val FILES = "files"
    const val TIMER = "timer"
    const val RING = "ring"
    const val SHARE = "share"
    val KINDS = listOf(FILES, TIMER, RING, SHARE)

    /** The colours to pick from: the laptop island's accents. */
    val COLOURS = listOf("Red" to 0xFFEB2F37.toInt(), "White" to 0xFFF2F2F2.toInt(), "Blue" to 0xFF3D8BFF.toInt(),
        "Green" to 0xFF3DD68C.toInt(), "Amber" to 0xFFFFB020.toInt(), "Pink" to 0xFFFF5FA2.toInt())

    private const val CHANNEL = "live"
    private const val TIMER_ID = 0x71AE
    private const val DONE_ID = 0x71AF
    private const val TRY_ID = 0x71B0
    private const val PROMOTE = "android.requestPromotedOngoing" // Notification.EXTRA_REQUEST_PROMOTED_ONGOING

    // ------------------------------------------------------------------ settings

    private fun prefs(c: Context) = c.getSharedPreferences("live", Context.MODE_PRIVATE)

    fun on(c: Context) = prefs(c).getBoolean("on", true)
    fun setOn(c: Context, v: Boolean) { prefs(c).edit().putBoolean("on", v).apply(); refresh(c) }
    fun kindOn(c: Context, kind: String) = prefs(c).getBoolean("k_$kind", true)
    fun setKind(c: Context, kind: String, v: Boolean) { prefs(c).edit().putBoolean("k_$kind", v).apply(); refresh(c) }
    /** Shows at all: switched on, and that kind too. */
    fun wants(c: Context, kind: String) = on(c) && kindOn(c, kind)

    fun colour(c: Context): Int = prefs(c).getInt("colour", COLOURS[0].second).let { saved -> COLOURS.firstOrNull { it.second == saved }?.second ?: COLOURS[0].second }
    fun setColour(c: Context, v: Int) { prefs(c).edit().putInt("colour", v).apply(); refresh(c) }
    fun colourName(c: Context) = COLOURS.first { it.second == colour(c) }.first

    /** The chip says a few words ("42%", "Ringing") or shows only Nyx's icon. */
    fun words(c: Context) = prefs(c).getBoolean("words", true)
    fun setWords(c: Context, v: Boolean) { prefs(c).edit().putBoolean("words", v).apply(); refresh(c) }

    /** Progress as a row of dots (in Nyx's style) or a plain line. */
    fun dots(c: Context) = prefs(c).getBoolean("dots", true)
    fun setDots(c: Context, v: Boolean) { prefs(c).edit().putBoolean("dots", v).apply(); refresh(c) }

    fun label(kind: String) = when (kind) {
        FILES -> "Files on their way"
        TIMER -> "The laptop's timer"
        RING -> "Find my phone"
        else -> "Screen and sound sharing"
    }

    fun about(kind: String) = when (kind) {
        FILES -> "Sending and receiving, with how far along"
        TIMER -> "Counting down, with pause, a minute more and stop"
        RING -> "While the laptop rings this phone, with Stop"
        else -> "Mirroring, this phone as the laptop's mic, and its sound there"
    }

    /** Android 16 and later draw them as chips; before that they're notifications as usual. */
    val chips get() = Build.VERSION.SDK_INT >= 36

    /** Android lets each person switch off an app's live updates; null when there's nothing to ask. */
    fun systemAllows(c: Context): Boolean? = if (Build.VERSION.SDK_INT >= 36)
        try { c.getSystemService(NotificationManager::class.java).canPostPromotedNotifications() } catch (e: Exception) { null } else null

    fun systemSettings(c: Context): Intent =
        // with all of Nyx's notifications off, the live-updates page alone can't fix it
        if (Build.VERSION.SDK_INT >= 36 && c.getSystemService(NotificationManager::class.java).areNotificationsEnabled()) Intent("android.settings.APP_NOTIFICATION_PROMOTION_SETTINGS").putExtra("android.provider.extra.APP_PACKAGE", c.packageName)
        else Intent("android.settings.APP_NOTIFICATION_SETTINGS").putExtra("android.provider.extra.APP_PACKAGE", c.packageName)

    // ------------------------------------------------------------------ shared by every kind

    /**
     * Makes a notification a live update when that kind is wanted: asks Android to promote it,
     * gives the chip its few words, and the card Nyx's colour. Ongoing notifications from other
     * parts of Nyx (mirroring, the mic) come through here too.
     */
    fun dress(c: Context, b: Notification.Builder, kind: String, chip: String?): Notification.Builder {
        if (!wants(c, kind)) return b
        b.setColor(colour(c))
        b.addExtras(Bundle().apply { putBoolean(PROMOTE, true) })
        // "Just the icon": an empty text keeps Android from showing a countdown there instead
        if (Build.VERSION.SDK_INT >= 36) { if (!words(c)) b.setShortCriticalText("") else if (chip != null) b.setShortCriticalText(chip) }
        return b
    }

    /** Far along out of 100: dots or a line in the chosen colour (a plain bar on older Android). */
    fun progress(c: Context, b: Notification.Builder, pct: Int, unknown: Boolean): Notification.Builder {
        if (Build.VERSION.SDK_INT < 36) return b.setProgress(100, pct.coerceIn(0, 100), unknown)
        val s = Notification.ProgressStyle().setStyledByProgress(true)
        if (unknown) s.setProgressIndeterminate(true)
        else {
            s.setProgress(pct.coerceIn(0, 100))
            // one piece in the chosen colour; for dots, a dot every tenth along it
            val col = colour(c)
            s.setProgressSegments(listOf(Notification.ProgressStyle.Segment(100).setColor(col)))
            if (dots(c)) s.setProgressPoints(Segments.points().map { Notification.ProgressStyle.Point(it).setColor(col) })
        }
        return b.setStyle(s)
    }

    /** Where the dots sit along the bar: every tenth, not at the very ends. */
    object Segments {
        fun points(): List<Int> = (10..90 step 10).toList()
    }

    @Volatile private var channelMade = false

    private fun channel(c: Context): NotificationManager {
        val nm = c.getSystemService(NotificationManager::class.java)
        if (channelMade) return nm
        channelMade = true
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Live updates", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "Files on their way, the laptop's timer and more, while they're going on"
            setSound(null, null)
            enableVibration(false)
            setShowBadge(false)
        })
        return nm
    }

    private fun open(c: Context): PendingIntent = PendingIntent.getActivity(c, 0x71A0,
        Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun base(c: Context, title: String, text: String) = Notification.Builder(c, CHANNEL)
        .setSmallIcon(R.drawable.ic_stat_nyx)
        .setContentTitle(title)
        .setContentText(text)
        .setContentIntent(open(c))
        .setOnlyAlertOnce(true)
        .setOngoing(true)
        .setShowWhen(false)
        .setVisibility(Notification.VISIBILITY_PRIVATE) // names stay off the lock screen: see the public versions

    private fun post(c: Context, id: Int, n: Notification) {
        try { channel(c).notify(id, n) } catch (e: Exception) { android.util.Log.w("Nyx", "live update: " + e) }
    }

    private fun cancel(c: Context, id: Int) {
        try { c.getSystemService(NotificationManager::class.java).cancel(id) } catch (e: Exception) {}
    }

    // ------------------------------------------------------------------ files

    /** One file on its way; called every half second or so. [toLaptop] says which way. */
    fun file(c: Context, id: Int, name: String, toLaptop: Boolean, laptop: String, sent: Long, size: Long) = try {
        if (!wants(c, FILES)) cancel(c, id) // switched off: no card at all (the file itself goes on)
        else showFile(c, id, name, toLaptop, laptop, sent, size)
    } catch (e: Exception) {} // a card never gets in the way of the file itself

    private fun showFile(c: Context, id: Int, name: String, toLaptop: Boolean, laptop: String, sent: Long, size: Long) {
        val pct = Transfer.percent(sent, size)
        val b = base(c, (if (toLaptop) "Sending " else "Receiving ") + name,
            (if (toLaptop) "To " else "From ") + laptop.ifBlank { "your laptop" } + " · " + Transfer.amount(sent, size))
            .setCategory(Notification.CATEGORY_PROGRESS)
        progress(c, b, pct, size <= 0)
        dress(c, b, FILES, if (size > 0) "$pct%" else if (toLaptop) "Sending" else "Getting")
        b.setTimeoutAfter(2 * 60_000L) // each update sets it again: only a stalled file's card goes by itself
        // on the lock screen: how far along, never the file's name
        val pub = Notification.Builder(c, CHANNEL).setSmallIcon(R.drawable.ic_stat_nyx).setColor(colour(c))
            .setContentTitle(if (toLaptop) "Sending a file" else "Receiving a file").setContentText(Transfer.amount(sent, size))
        progress(c, pub, pct, size <= 0)
        b.setPublicVersion(pub.build())
        post(c, id, b.build())
    }

    fun fileDone(c: Context, id: Int) = cancel(c, id)

    /** The words and numbers for a file on its way. */
    object Transfer {
        fun percent(sent: Long, size: Long) = if (size > 0) (sent * 100 / size).toInt().coerceIn(0, 100) else 0
        fun amount(sent: Long, size: Long) = if (size > 0) mb(sent) + " of " + mb(size) else mb(sent)
        private fun mb(b: Long): String = when {
            b >= 1L shl 30 -> String.format(java.util.Locale.ROOT, "%.1f GB", b / (1024.0 * 1024 * 1024))
            b >= 1L shl 20 -> String.format(java.util.Locale.ROOT, "%.1f MB", b / (1024.0 * 1024))
            else -> "${(b + 1023) / 1024} KB"
        }
    }

    // ------------------------------------------------------------------ the laptop's timer

    /**
     * Where the laptop's timer was last said to be. A running one keeps when it ends, on the phone's
     * steady clock (a change of the phone's time doesn't move it), not how long it had.
     */
    private class TimerNow(val running: Boolean, val left: Int, val set: Int, val endsAt: Long) {
        fun msLeft() = if (running) (endsAt - SystemClock.elapsedRealtime()).coerceAtLeast(0) else left * 1000L
        fun leftNow() = ((msLeft() + 999) / 1000).toInt()
        val over get() = running && msLeft() <= 0
    }

    @Volatile private var lastTimer: TimerNow? = null
    /** The laptop said no to the phone's buttons ("Allow control from the phone" is off there). */
    @Volatile var timerRefused = false

    /** The laptop says where its timer is: going, paused, done or off. */
    fun timer(c: Context, m: JSONObject) {
        if (m.optBoolean("done")) { lastTimer = null; cancel(c, TIMER_ID); if (wants(c, TIMER)) timesUp(c); return }
        if (!m.optBoolean("on")) { lastTimer = null; cancel(c, TIMER_ID); return }
        val left = m.optInt("left").coerceIn(0, 24 * 3600)
        val running = m.optBoolean("running")
        lastTimer = TimerNow(running, left, m.optInt("set").coerceAtLeast(1), SystemClock.elapsedRealtime() + left * 1000L)
        showTimer(c)
    }

    private fun showTimer(c: Context) = try {
        val now = lastTimer
        // a running one already past its end (the laptop went quiet) isn't shown again
        if (now == null || now.over || !wants(c, TIMER)) cancel(c, TIMER_ID)
        else postTimer(c, now)
    } catch (e: Exception) {}

    private fun postTimer(c: Context, now: TimerNow) {
        val running = now.running
        val left = now.leftNow()
        val set = now.set
        val b = base(c, if (running) "Laptop timer" else "Laptop timer paused",
            if (running) "Ends at " + endsAt(c, left) else Clock.of(left) + " left of " + Clock.of(set))
            .setCategory(Notification.CATEGORY_STOPWATCH)
            .setVisibility(Notification.VISIBILITY_PUBLIC) // only a time: fine on the lock screen
        if (running) {
            // Android counts it down itself: nothing is sent while it runs
            val ms = now.msLeft()
            b.setWhen(System.currentTimeMillis() + ms).setShowWhen(true).setUsesChronometer(true).setChronometerCountDown(true)
            // if the laptop goes quiet without saying (asleep, say), the card doesn't count on past zero
            b.setTimeoutAfter(ms + 60_000L)
        }
        if (!timerRefused) {
            // says which it means: a late tap can't undo what the laptop already did
            b.addAction(action(c, if (running) "Pause" else "Go on", if (running) "pause" else "resume", 1))
            b.addAction(action(c, "+1 min", "add", 2))
            b.addAction(action(c, "Stop", "reset", 3))
        } else b.setSubText("Buttons are off: Allow control from the phone, on the laptop")
        dress(c, b, TIMER, if (running) null else Clock.of(left)) // while it runs, the chip shows the time going down
        post(c, TIMER_ID, b.build())
    }

    /** The laptop answered a button with "control is off there": the card loses its buttons. */
    fun refused(c: Context) {
        if (timerRefused) return
        timerRefused = true
        showTimer(c)
    }

    private fun endsAt(c: Context, left: Int): String =
        android.text.format.DateFormat.getTimeFormat(c).format(java.util.Date(System.currentTimeMillis() + left * 1000L))

    private fun timesUp(c: Context) {
        val b = Notification.Builder(c, CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_nyx)
            .setContentTitle("Time's up")
            .setContentText("The laptop's timer has ended.")
            .setContentIntent(open(c))
            .setColor(colour(c))
            .setAutoCancel(true)
            .setTimeoutAfter(5 * 60_000L)
            .setCategory(Notification.CATEGORY_REMINDER)
        post(c, DONE_ID, b.build())
    }

    /** "25:00", or "1:05:00" past an hour (as the laptop writes it). */
    object Clock {
        fun of(s: Int): String = if (s >= 3600) String.format(java.util.Locale.ROOT, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60)
            else String.format(java.util.Locale.ROOT, "%d:%02d", s / 60, s % 60)
    }

    private fun action(c: Context, label: String, cmd: String, code: Int): Notification.Action {
        val i = Intent(c, TimerReceiver::class.java).setAction("com.amak.phonebridge.TIMER_" + cmd).putExtra("cmd", cmd)
        val p = PendingIntent.getBroadcast(c, 0x71B0 + code, i, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        return Notification.Action.Builder(null, label, p).build()
    }

    /** Not exported: only Nyx's own buttons send the laptop's timer these. */
    class TimerReceiver : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            val cmd = i.getStringExtra("cmd") ?: return
            if (cmd !in listOf("pause", "resume", "add", "reset")) return
            val link = LinkService.instance
            if (link != null && LinkService.linkKind.isNotEmpty()) link.send(JSONObject().put("t", "pc_timer_cmd").put("cmd", cmd))
            else { cancel(c, TIMER_ID); android.widget.Toast.makeText(c, "The laptop isn't linked right now.", android.widget.Toast.LENGTH_SHORT).show() }
        }
    }

    // ------------------------------------------------------------------ the rest

    @Volatile private var cleared = false

    /** Nyx starts again (after Android ended it, say): nothing from before is still going on. */
    fun clearLeftovers(c: Context) {
        if (cleared) return // once per start of Nyx: a restarted link service mustn't take away what's going on
        cleared = true
        try {
            val nm = c.getSystemService(NotificationManager::class.java)
            for (n in nm.activeNotifications) if (n.notification.channelId == CHANNEL && n.id != DONE_ID || n.id == CallWire.NOTIF_ID || n.id == ScreenWire.NOTIF_ID) nm.cancel(n.tag, n.id)
        } catch (e: Exception) {}
    }

    /** The link ended: nothing from that laptop is going on any more. */
    fun laptopGone(c: Context) {
        lastTimer = null
        timerRefused = false
        cancel(c, TIMER_ID)
    }

    /** A setting changed: what's showing now follows it. */
    private fun refresh(c: Context) = showTimer(c)

    @Volatile private var trying = 0L

    /** Whether a live update can show at all right now (notifications allowed, and Android's own switch). */
    fun canShow(c: Context): Boolean {
        val nm = c.getSystemService(NotificationManager::class.java)
        return nm.areNotificationsEnabled() && systemAllows(c) != false
    }

    /** A pretend file, so you can see the look you chose. */
    fun tryIt(c: Context) {
        val app = c.applicationContext
        val me = SystemClock.uptimeMillis().also { trying = it } // a second tap starts it again, not twice
        val h = Handler(Looper.getMainLooper())
        val start = SystemClock.uptimeMillis()
        val size = 48L shl 20
        val step = object : Runnable {
            override fun run() {
                if (trying != me) return
                val t = (SystemClock.uptimeMillis() - start) / 8000.0
                if (t >= 1) { cancel(app, TRY_ID); return }
                val b = base(app, "Sending Holiday photos.zip", "This is how a live update looks · " + Transfer.amount((size * t).toLong(), size))
                    .setCategory(Notification.CATEGORY_PROGRESS)
                progress(app, b, (t * 100).toInt(), false)
                // shown whatever the switches say: you asked to see it
                b.setColor(colour(app)).addExtras(Bundle().apply { putBoolean(PROMOTE, true) })
                if (Build.VERSION.SDK_INT >= 36 && words(app)) b.setShortCriticalText("${(t * 100).toInt()}%")
                post(app, TRY_ID, b.build())
                h.postDelayed(this, 400)
            }
        }
        h.post(step)
    }
}
