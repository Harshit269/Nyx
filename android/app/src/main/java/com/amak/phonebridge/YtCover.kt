package com.amak.phonebridge

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import org.json.JSONArray
import org.json.JSONObject
import java.io.InputStream
import java.net.URL
import java.util.Locale
import java.util.concurrent.Executors
import javax.net.ssl.HttpsURLConnection

/**
 * YouTube tells Android a video's title and channel but usually no picture, so this asks youtube.com
 * for the video with exactly that title and channel and takes its picture. Nothing but the title and
 * channel is sent: no account, no cookies. Music controls > YouTube pictures switches it off.
 */
object YtCover {
    const val PKG = "com.google.android.youtube"
    private const val MAX_ANSWER = 4_000_000
    private const val MAX_PICTURE = 1_000_000
    private val worker by lazy { Executors.newSingleThreadExecutor() }

    // the last one asked for; only touched under the lock
    private var key = ""
    private var picture: Bitmap? = null
    private var busy = false
    private var asked = 0L // not found or offline: not again for a minute

    /** The picture when it's here; [pending] while it's being looked for. Calls [ready] (on its own thread) once that ends. */
    class Answer(val picture: Bitmap?, val pending: Boolean)

    fun get(title: String, channel: String, seconds: Long, ready: () -> Unit): Answer {
        if (title.isEmpty() || channel.isEmpty()) return Answer(null, false)
        val k = "$title|$channel"
        synchronized(this) {
            if (k == key && (picture != null || busy || System.nanoTime() - asked < 60_000_000_000L)) return Answer(picture, busy)
            asked = System.nanoTime()
            key = k; picture = null; busy = true
        }
        worker.execute {
            val wanted = synchronized(this) { key == k } // skipped past already?
            val p = if (!wanted) null else try { look(title, channel, seconds) } catch (e: Throwable) { null }
            val mine = synchronized(this) { (key == k).also { if (it) { picture = p; busy = false } } }
            if (mine) ready()
        }
        return Answer(null, true)
    }

    private fun look(title: String, channel: String, seconds: Long): Bitmap? {
        val ask = JSONObject().put("query", "$title $channel").put("context", JSONObject().put("client", JSONObject()
            .put("clientName", "WEB").put("clientVersion", "2.20240101.00.00").put("hl", Locale.getDefault().language)))
        val id = open("https://www.youtube.com/youtubei/v1/search?prettyPrint=false", ask.toString())
            .use { find(String(read(it, MAX_ANSWER), Charsets.UTF_8), title, channel, seconds) } ?: return null
        val bytes = open("https://i.ytimg.com/vi/$id/hqdefault.jpg", null).use { read(it, MAX_PICTURE) }
        val size = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, size)
        if (size.outWidth !in 1..2000 || size.outHeight !in 1..2000) return null
        val b = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return null
        val h = b.width * 9 / 16 // it comes with black bars above and below
        return if (h in 1 until b.height) Bitmap.createBitmap(b, 0, (b.height - h) / 2, b.width, h) else b
    }

    private fun open(url: String, body: String?): InputStream {
        val h = URL(url).openConnection() as HttpsURLConnection
        h.connectTimeout = 8_000
        h.readTimeout = 10_000
        h.instanceFollowRedirects = false
        h.setRequestProperty("User-Agent", "Mozilla/5.0")
        if (body != null) {
            h.doOutput = true
            h.setRequestProperty("Content-Type", "application/json")
            h.outputStream.use { it.write(body.toByteArray()) }
        }
        if (h.responseCode != 200) { h.disconnect(); throw java.io.IOException("answered ${h.responseCode}") }
        return h.inputStream
    }

    private fun read(s: InputStream, max: Int): ByteArray {
        val out = java.io.ByteArrayOutputStream()
        val buf = ByteArray(16 * 1024)
        while (true) {
            val n = s.read(buf)
            if (n < 0) return out.toByteArray()
            if (out.size() + n > max) throw java.io.IOException("too big")
            out.write(buf, 0, n)
        }
    }

    // ------------------------------------------------------------------ the rules (no Android in here)

    private fun plain(s: String) = java.text.Normalizer.normalize(s, java.text.Normalizer.Form.NFKC)
        .replace(Regex("\\s+"), " ").trim().lowercase(Locale.ROOT)

    /** "1:02:03" in seconds; null for anything else. */
    fun length(t: String): Long? =
        if (!t.matches(Regex("\\d{1,3}(:\\d{2}){1,2}"))) null else t.split(':').fold(0L) { a, p -> a * 60 + p.toLong() }

    /** The id of the video with this title and channel (the closest length of several) in YouTube's answer; null when there's none. */
    fun find(json: String, title: String, channel: String, seconds: Long): String? {
        val all = ArrayList<JSONObject>()
        fun walk(x: Any?, depth: Int) {
            if (depth > 60) return
            when (x) {
                is JSONObject -> {
                    x.optJSONObject("videoRenderer")?.let { all.add(it) }
                    for (k in x.keys()) walk(x.opt(k), depth + 1)
                }
                is JSONArray -> for (i in 0 until x.length()) walk(x.opt(i), depth + 1)
            }
        }
        try { walk(JSONObject(json), 0) } catch (e: Exception) { return null }
        fun text(o: JSONObject?): String {
            if (o == null) return ""
            val r = o.optJSONArray("runs") ?: return o.optString("simpleText")
            return (0 until r.length()).joinToString("") { r.optJSONObject(it)?.optString("text").orEmpty() }
        }
        var first: String? = null // the length may be an ad's, so it only decides between several
        for (v in all) {
            val id = v.optString("videoId")
            if (!id.matches(Regex("[A-Za-z0-9_-]{11}"))) continue
            if (plain(text(v.optJSONObject("title"))) != plain(title)) continue
            val by = v.optJSONObject("ownerText") ?: v.optJSONObject("longBylineText")
            if (plain(text(by)) != plain(channel)) continue
            val len = length(text(v.optJSONObject("lengthText")))
            if (len != null && kotlin.math.abs(len - seconds) <= 3) return id
            if (first == null) first = id
        }
        return first
    }
}
