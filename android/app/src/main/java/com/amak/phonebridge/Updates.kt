package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.URL
import java.security.MessageDigest
import javax.net.ssl.HttpsURLConnection

/**
 * Looks on GitHub, about once a day, for a newer Nyx (the question carries nothing about you or
 * your laptop), tells you with a notification and a card in the app, and installs it when you ask.
 * A download is only used when it comes from Nyx's own release page, its size and SHA-256 match
 * what GitHub lists, and it's signed with the same key as this copy. Android then asks you too.
 */
object Updates {
    private const val REPO = "Harshit269/Nyx"
    private const val API = "https://api.github.com/repos/$REPO/releases/latest"
    const val RELEASES = "https://github.com/$REPO/releases/"
    const val ASSET = "Nyx-phone.apk"
    private const val MAX_SIZE = 100_000_000L
    private const val DAY = 23 * 3_600_000L
    private const val CHANNEL = "updates"
    private const val NOTIF_ID = 0x4E58
    private const val ASK_ID = 7341
    private const val JOB = 7301
    private val main by lazy { Handler(Looper.getMainLooper()) }

    class Release(val version: String, val page: String, val url: String, val size: Long, val sha256: String)

    /** What the card in Nyx says while something's happening; empty when nothing is. */
    @Volatile var status = ""
        private set
    @Volatile var busy = false
        private set
    /** The card listens here (called on the main thread). */
    var onChange: (() -> Unit)? = null

    private fun say(s: String, working: Boolean) = main.post { status = s; busy = working; onChange?.invoke() }

    // ------------------------------------------------------------------ the rules (no Android in here)

    /** "v1.6.0" or "1.6" as numbers; null for anything else. */
    fun tag(t: String?): List<Int>? {
        val m = Regex("""^v?(\d{1,4})\.(\d{1,4})(?:\.(\d{1,4}))?$""").find(t ?: "") ?: return null
        return listOf(m.groupValues[1].toInt(), m.groupValues[2].toInt(), m.groupValues[3].ifEmpty { "0" }.toInt())
    }

    fun newer(candidate: String?, current: String?): Boolean {
        val a = tag(candidate) ?: return false
        val b = tag(current) ?: return false
        for (i in 0..2) if (a[i] != b[i]) return a[i] > b[i]
        return false
    }

    /** GitHub's answer; null when there's no finished release with a checked download in it. */
    fun parse(json: String): Release? = try {
        val o = JSONObject(json)
        val t = o.optString("tag_name")
        val n = tag(t)
        if (o.optBoolean("draft") || o.optBoolean("prerelease") || n == null) null
        else {
            val list = o.optJSONArray("assets")
            (0 until (list?.length() ?: 0)).map { list!!.getJSONObject(it) }
                .firstOrNull { it.optString("name") == ASSET && it.optString("state") == "uploaded" }
                ?.let { a ->
                    val url = RELEASES + "download/" + t + "/" + ASSET
                    val hash = Regex("^sha256:([0-9a-fA-F]{64})$").find(a.optString("digest"))?.groupValues?.get(1)
                    val size = a.optLong("size")
                    if (hash == null || size !in 1..MAX_SIZE || a.optString("browser_download_url") != url) null
                    else Release(n.joinToString("."), RELEASES + "tag/" + t, url, size, hash.lowercase())
                }
        }
    } catch (e: Exception) { null }

    /** Saves it only if its size and SHA-256 are right; otherwise nothing is left behind. */
    fun save(body: InputStream, size: Long, sha256: String, to: File, progress: (Int) -> Unit) {
        var ok = false
        try {
            val sha = MessageDigest.getInstance("SHA-256")
            var got = 0L
            to.outputStream().use { out ->
                val buf = ByteArray(64 * 1024)
                while (true) {
                    val n = body.read(buf)
                    if (n < 0) break
                    got += n
                    if (got > size) throw IOException("The download was bigger than it should be, so Nyx threw it away.")
                    sha.update(buf, 0, n)
                    out.write(buf, 0, n)
                    progress((got * 100 / size).toInt())
                }
            }
            if (got != size) throw IOException("The download stopped early. Try again.")
            if (sha.digest().joinToString("") { "%02x".format(it) } != sha256)
                throw IOException("The download doesn't match Nyx's release, so Nyx threw it away.")
            ok = true
        } finally {
            if (!ok) to.delete()
        }
    }

    /**
     * Back from Android's "install unknown apps" switch: the update goes on by itself when you were
     * sent there a moment ago. Later than that it would come as a surprise, so then you tap Update again.
     */
    fun carryOn(askedAt: Long, now: Long) = askedAt > 0 && now - askedAt in 0..5 * 60_000L

    // ------------------------------------------------------------------ checking

    private fun prefs(c: Context) = c.getSharedPreferences("updates", Context.MODE_PRIVATE)
    fun current(c: Context): String =
        try { c.packageManager.getPackageInfo(c.packageName, 0).versionName ?: "0.0" } catch (e: Exception) { "0.0" }

    fun auto(c: Context) = prefs(c).getBoolean("auto", true)
    fun setAuto(c: Context, on: Boolean) {
        prefs(c).edit().putBoolean("auto", on).apply()
        if (on) schedule(c) else c.getSystemService(JobScheduler::class.java)?.cancel(JOB)
    }

    fun lastChecked(c: Context) = prefs(c).getLong("checked", 0L)
    private fun due(c: Context): Boolean {
        val at = lastChecked(c)
        val now = System.currentTimeMillis()
        return at <= 0 || at > now + 300_000 || now - at > DAY
    }

    /** The newer release already found, if there is one. */
    fun available(c: Context): Release? {
        val r = parse(prefs(c).getString("latest", "") ?: "") ?: return null
        return if (newer(r.version, current(c))) r else null
    }

    /** Android runs the check about once a day, even when the bridge is off. */
    fun schedule(c: Context) {
        if (!auto(c)) return
        try {
            val js = c.getSystemService(JobScheduler::class.java) ?: return
            if (js.getPendingJob(JOB) != null) return
            js.schedule(JobInfo.Builder(JOB, ComponentName(c, UpdateJob::class.java))
                .setPeriodic(24 * 3_600_000L)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .setPersisted(true)
                .build())
        } catch (e: Exception) {}
    }

    fun checkIfDue(c: Context) { if (auto(c) && due(c)) check(c, byHand = false) }

    fun check(c: Context, byHand: Boolean, done: (() -> Unit)? = null) {
        val app = c.applicationContext
        if (busy) { done?.invoke(); return }
        if (byHand) say("Checking…", true)
        Thread {
            try {
                val json = open(API).use { read(it, 1_000_000) }
                val r = parse(json)
                val e = prefs(app).edit().putLong("checked", System.currentTimeMillis())
                // the list of downloads only, so nothing else of GitHub's page is kept
                if (r != null) e.putString("latest", keep(r)) else e.remove("latest")
                e.apply()
                if (r != null && newer(r.version, current(app)) && !byHand) tell(app, r)
                if (byHand) say(if (available(app) == null) "You have the newest version." else "", false)
                else main.post { onChange?.invoke() }
            } catch (e: Exception) {
                if (byHand) say("Couldn't reach GitHub. Check the internet connection and try again.", false)
            }
            done?.invoke()
        }.apply { name = "nyx-update-check" }.start()
    }

    private fun keep(r: Release) = JSONObject().put("tag_name", r.page.substringAfterLast('/')).put("assets", org.json.JSONArray().put(
        JSONObject().put("name", ASSET).put("state", "uploaded").put("size", r.size).put("digest", "sha256:" + r.sha256)
            .put("browser_download_url", r.url))).toString()

    private fun open(url: String): InputStream {
        val h = URL(url).openConnection() as HttpsURLConnection
        h.connectTimeout = 15_000
        h.readTimeout = 30_000
        h.setRequestProperty("User-Agent", "Nyx") // GitHub requires a name; nothing else is sent
        if (h.responseCode != 200) { h.disconnect(); throw IOException("GitHub answered ${h.responseCode}") }
        return h.inputStream
    }

    private fun read(s: InputStream, max: Int): String {
        val out = java.io.ByteArrayOutputStream()
        val buf = ByteArray(16 * 1024)
        while (true) {
            val n = s.read(buf)
            if (n < 0) break
            out.write(buf, 0, n)
            if (out.size() > max) throw IOException("too long")
        }
        return out.toString("UTF-8")
    }

    /** One notification per version. */
    private fun tell(c: Context, r: Release) {
        if (prefs(c).getString("told", "") == r.version) return
        prefs(c).edit().putString("told", r.version).apply()
        try {
            val nm = c.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Nyx updates", NotificationManager.IMPORTANCE_DEFAULT))
            val open = PendingIntent.getActivity(c, NOTIF_ID,
                Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            nm.notify(NOTIF_ID, Notification.Builder(c, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle("Nyx ${r.version} is available")
                .setContentText("Tap to open Nyx and update.")
                .setContentIntent(open)
                .setAutoCancel(true)
                .build())
        } catch (e: Exception) {}
    }

    fun clearNotice(c: Context) {
        try { c.getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
    }

    // ------------------------------------------------------------------ installing

    fun install(c: Context, r: Release) {
        if (busy) return
        val app = c.applicationContext
        say("Downloading…", true)
        Thread {
            val dir = File(app.cacheDir, "update")
            val apk = File(dir, ASSET)
            try {
                dir.mkdirs()
                apk.delete()
                var shown = -1
                open(r.url).use { body ->
                    save(body, r.size, r.sha256, apk) { p -> if (p != shown) { shown = p; say(if (p < 100) "Downloading… $p%" else "Checking…", true) } }
                }
                val problem = wrong(app, apk)
                if (problem != null) throw IOException(problem)
                say("Android asks you to confirm…", true) // before it's asked: the answer can be back at once
                hand(app, apk)
            } catch (e: Exception) {
                say(if (e is java.net.UnknownHostException || e is java.net.SocketException || e is java.net.SocketTimeoutException)
                    "Couldn't reach GitHub. Check the internet connection and try again."
                else e.message ?: "Couldn't update.", false)
            } finally {
                apk.delete()
            }
        }.apply { name = "nyx-update" }.start()
    }

    /** What's wrong with the downloaded app, if anything: it must be Nyx, newer, and signed by the same key. */
    private fun wrong(c: Context, apk: File): String? {
        val pm = c.packageManager
        @Suppress("DEPRECATION")
        val flags = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val theirs = pm.getPackageArchiveInfo(apk.path, flags) ?: return "The download isn't a working app."
        val mine = pm.getPackageInfo(c.packageName, flags)
        if (theirs.packageName != c.packageName) return "The download isn't Nyx."
        if (code(theirs) <= code(mine)) return "The download isn't newer than this Nyx."
        val a = signers(theirs)
        val b = signers(mine)
        if (a.isNotEmpty() && b.isNotEmpty() && a.intersect(b).isEmpty())
            return "This Nyx is a test build, so Android won't update it. Uninstall it, then install the new one from the website."
        return null
    }

    @Suppress("DEPRECATION")
    private fun code(p: PackageInfo): Long = if (Build.VERSION.SDK_INT >= 28) p.longVersionCode else p.versionCode.toLong()

    @Suppress("DEPRECATION")
    private fun signers(p: PackageInfo): Set<String> {
        val s = if (Build.VERSION.SDK_INT >= 28) p.signingInfo?.let { if (it.hasMultipleSigners()) it.apkContentsSigners else it.signingCertificateHistory }
                else p.signatures
        return s?.map { it.toCharsString() }?.toSet() ?: emptySet()
    }

    /** Gives the checked app to Android, which asks you before it replaces this one. */
    private fun hand(c: Context, apk: File) {
        val pi = c.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        params.setAppPackageName(c.packageName)
        params.setSize(apk.length())
        val id = pi.createSession(params)
        try {
            pi.openSession(id).use { s ->
                s.openWrite("nyx", 0, apk.length()).use { out ->
                    apk.inputStream().use { it.copyTo(out) }
                    s.fsync(out)
                }
                // Android fills in the answer, so this one has to be changeable; it only reaches Nyx itself
                val flags = PendingIntent.FLAG_UPDATE_CURRENT or if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
                s.commit(PendingIntent.getBroadcast(c, id, Intent(c, Result::class.java), flags).intentSender)
            }
        } catch (e: Exception) {
            try { pi.abandonSession(id) } catch (x: Exception) {}
            throw e
        }
    }

    private fun askLater(c: Context, ask: Intent) {
        try {
            val nm = c.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel("nyx_update_ask", "Updates", NotificationManager.IMPORTANCE_HIGH))
            val pi = PendingIntent.getActivity(c, ASK_ID, ask, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            nm.notify(ASK_ID, Notification.Builder(c, "nyx_update_ask")
                .setSmallIcon(R.drawable.ic_stat_nyx)
                .setContentTitle("Nyx update ready")
                .setContentText("Tap to install it.")
                .setContentIntent(pi).setAutoCancel(true).setTimeoutAfter(15 * 60_000).build())
        } catch (e: Exception) {}
    }

    /** Android's answers while installing. */
    class Result : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            val status = i.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)
            // answered, either way: the notification has nothing more to ask
            if (status != PackageInstaller.STATUS_PENDING_USER_ACTION)
                try { c.getSystemService(NotificationManager::class.java).cancel(ASK_ID) } catch (e: Exception) {}
            when (status) {
                PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                    @Suppress("DEPRECATION")
                    val ask = if (Build.VERSION.SDK_INT >= 33) i.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)
                              else i.getParcelableExtra(Intent.EXTRA_INTENT)
                    if (ask == null) { say("Android couldn't show its question. Open Nyx and try again.", false); return }
                    ask.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    // Android 10+ quietly ignores this when Nyx isn't on screen (you switched apps
                    // during the download), so the question also waits in a notification
                    try { c.startActivity(ask) } catch (e: Exception) {}
                    askLater(c, ask)
                    say("Tap Update in Android's question (or in Nyx's notification).", false)
                }
                PackageInstaller.STATUS_SUCCESS -> say("", false)
                PackageInstaller.STATUS_FAILURE_ABORTED -> say("Not updated: cancelled.", false)
                PackageInstaller.STATUS_FAILURE_CONFLICT, PackageInstaller.STATUS_FAILURE_INCOMPATIBLE ->
                    say("Android won't install it over this copy. Get the new one from the website.", false)
                PackageInstaller.STATUS_FAILURE_STORAGE -> say("The phone is out of space.", false)
                PackageInstaller.STATUS_FAILURE_BLOCKED -> say("Android blocked the update.", false)
                else -> say("Android couldn't install the update.", false)
            }
        }
    }
}

/** The daily check, run by Android. */
class UpdateJob : JobService() {
    override fun onStartJob(p: JobParameters): Boolean {
        Updates.check(this, byHand = false) { jobFinished(p, false) }
        return true
    }
    override fun onStopJob(p: JobParameters) = false
}
