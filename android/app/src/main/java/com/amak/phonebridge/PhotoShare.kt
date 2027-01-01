package com.amak.phonebridge

import android.Manifest
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.database.Cursor
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.media.ExifInterface
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.provider.MediaStore
import android.util.Base64
import android.util.Size
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.util.concurrent.ConcurrentHashMap

/**
 * Photos and screenshots on the laptop. Only after you allow Nyx to see your photos
 * (Nyx > Photos on laptop). The laptop gets small previews of the newest pictures, and of an album
 * when you open it there; a full picture is sent only when you click it on the laptop. New
 * screenshots are announced, so the laptop can show them straight away.
 */
object PhotoShare {
    const val LIMIT = 30
    private val thread = HandlerThread("nyx-photos").apply { start() }
    private val bg = Handler(thread.looper)
    private var observer: ContentObserver? = null
    private var newest: Pic? = null // the newest picture announced
    private val fetching = ConcurrentHashMap<String, Boolean>() // transfer ids of pictures the laptop asked for

    fun permission(): String =
        if (Build.VERSION.SDK_INT >= 33) Manifest.permission.READ_MEDIA_IMAGES else Manifest.permission.READ_EXTERNAL_STORAGE

    /** Full access, or (Android 14+) "Select photos": only the ones you picked. */
    fun allowed(ctx: Context): Boolean =
        ctx.checkSelfPermission(permission()) == PackageManager.PERMISSION_GRANTED ||
            (Build.VERSION.SDK_INT >= 34 &&
                ctx.checkSelfPermission(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) == PackageManager.PERMISSION_GRANTED)

    fun isFetch(id: String) = fetching.remove(id) != null

    fun start(from: Context) {
        val ctx = from.applicationContext // kept for long: never a screen
        if (observer != null || !allowed(ctx)) return
        val o = object : ContentObserver(bg) {
            override fun onChange(selfChange: Boolean) = announceNew(ctx)
        }
        try {
            ctx.contentResolver.registerContentObserver(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, true, o)
            observer = o
        } catch (e: Exception) {}
        bg.post { newest = query(ctx, 1).firstOrNull() }
    }

    fun stop(ctx: Context) {
        observer?.let { try { ctx.contentResolver.unregisterContentObserver(it) } catch (e: Exception) {} }
        observer = null
    }

    private class Pic(val id: Long, val name: String, val added: Long, val shot: Boolean, val uri: Uri, val album: String) {
        fun after(o: Pic?) = o == null || later(added, id, o.added, o.id)
    }

    /** The newest pictures first, or only those that came after one. */
    private fun query(ctx: Context, limit: Int, after: Pic? = null): List<Pic> {
        val out = ArrayList<Pic>()
        val where = if (after != null) "${MediaStore.Images.Media.DATE_ADDED} >= ?" else null
        val args = if (after != null) arrayOf(after.added.toString()) else null
        try {
            ctx.contentResolver.query(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, columns(), where, args, order)?.use { c ->
                while (c.moveToNext() && out.size < limit) {
                    out.add(pic(c))
                }
            }
        } catch (e: Exception) {}
        return out.filter { it.after(after) }
    }

    private fun pathColumn() = if (Build.VERSION.SDK_INT >= 29) MediaStore.Images.Media.RELATIVE_PATH else @Suppress("DEPRECATION") MediaStore.Images.Media.DATA

    /** _ID, DISPLAY_NAME, DATE_ADDED, path, BUCKET_ID. */
    private fun pic(c: Cursor): Pic {
        val id = c.getLong(0)
        val name = c.getString(1) ?: "photo.jpg"
        val path = c.getString(3).orEmpty()
        val shot = path.contains("Screenshot", ignoreCase = true) || name.startsWith("Screenshot", ignoreCase = true)
        return Pic(id, name, c.getLong(2), shot, ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id), c.getString(4).orEmpty())
    }

    // ---------------------------------------------------------- albums

    private class Album(val id: String, val name: String, val kind: String) {
        var count = 0
        var newest = 0L
        val covers = ArrayList<Pic>(3)
        fun add(p: Pic) { count++; if (p.added > newest) newest = p.added; if (covers.size < 3) covers.add(p) }
    }

    @Volatile private var askedAlbums = 0 // which question is the last: an older one stops
    @Volatile private var asked = 0

    private fun columns() = arrayOf(MediaStore.Images.Media._ID, MediaStore.Images.Media.DISPLAY_NAME, MediaStore.Images.Media.DATE_ADDED,
        pathColumn(), MediaStore.Images.Media.BUCKET_ID, MediaStore.Images.Media.BUCKET_DISPLAY_NAME)

    private val order = "${MediaStore.Images.Media.DATE_ADDED} DESC, ${MediaStore.Images.Media._ID} DESC"

    /** Every folder with pictures in it, a few at a time, each with three small covers. */
    fun sendAlbums(ctx: Context) {
        val mine = ++askedAlbums
        bg.post {
            val svc = LinkService.instance ?: return@post
            if (!allowed(ctx)) { svc.send(JSONObject().put("t", "albums").put("allowed", false)); return@post }
            val all = Album(Albums.ALL, "All photos", "all")
            val by = LinkedHashMap<String, Album>()
            try {
                ctx.contentResolver.query(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, columns(), null, null, order)?.use { c ->
                    while (c.moveToNext()) {
                        val p = pic(c)
                        all.add(p)
                        if (p.album.isEmpty()) continue
                        // before Android 10 the path is the whole file's
                        val folder = c.getString(3).orEmpty().let { if (Build.VERSION.SDK_INT >= 29) it else it.substringBeforeLast('/').removePrefix("/storage/emulated/0/") }
                        by.getOrPut(p.album) { Album(p.album, Albums.name(c.getString(5).orEmpty(), folder), Albums.kind(folder)) }.add(p)
                    }
                }
            } catch (e: Exception) {}
            val list = (if (all.count > 0) listOf(all) else emptyList()) +
                by.values.sortedWith(compareBy<Album> { Albums.order(it.kind) }.thenByDescending { it.newest }).take(200)
            val parts = list.chunked(6).ifEmpty { listOf(emptyList()) }
            // one part at a time, so an album opened meanwhile doesn't wait for all of them
            fun next(i: Int) { bg.post {
                if (mine != askedAlbums || i >= parts.size) return@post
                val part = parts[i]
                val arr = JSONArray()
                for (a in part) arr.put(JSONObject().put("id", a.id).put("name", a.name).put("kind", a.kind).put("count", a.count).put("time", a.newest * 1000)
                    .put("covers", JSONArray().apply { a.covers.forEachIndexed { n, p -> thumb(ctx, p.uri, if (n == 0) 320 else 200)?.let { put(it) } } }))
                svc.send(JSONObject().put("t", "albums").put("allowed", true).put("part", i).put("items", arr).put("more", i < parts.size - 1))
                next(i + 1)
            } }
            next(0)
        }
    }

    /** The next pictures of one album, newest first, a few at a time. */
    fun sendAlbum(ctx: Context, id: String, from: Int, req: String) {
        if (!Albums.valid(id) || from !in 0..1_000_000) return
        val mine = ++asked
        bg.post {
            val svc = LinkService.instance ?: return@post
            if (!allowed(ctx)) { svc.send(JSONObject().put("t", "albums").put("allowed", false)); return@post }
            val pics = ArrayList<Pic>()
            var total = 0
            try {
                val where = if (id == Albums.ALL) null else "${MediaStore.Images.Media.BUCKET_ID} = ?"
                ctx.contentResolver.query(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, columns(), where, if (id == Albums.ALL) null else arrayOf(id), order)?.use { c ->
                    total = c.count
                    if (c.moveToPosition(from)) do pics.add(pic(c)) while (pics.size < Albums.PAGE && c.moveToNext())
                }
            } catch (e: Exception) {}
            val parts = pics.chunked(12).ifEmpty { listOf(emptyList()) }
            var at = from
            for ((i, part) in parts.withIndex()) {
                if (mine != asked) return@post // another album was opened
                val arr = JSONArray()
                part.forEach { arr.put(json(ctx, it)) }
                at += part.size
                svc.send(JSONObject().put("t", "album").put("id", id).put("req", req.take(40)).put("items", arr).put("total", total)
                    .put("next", at).put("done", i == parts.size - 1))
            }
        }
    }

    private fun thumb(ctx: Context, uri: Uri, side: Int = 320): String? = try {
        val b: Bitmap = if (Build.VERSION.SDK_INT >= 29) ctx.contentResolver.loadThumbnail(uri, Size(side, side), null)
        else {
            val o = BitmapFactory.Options()
            fun read() = ctx.contentResolver.openInputStream(uri)!!.use { BitmapFactory.decodeStream(it, null, o) }
            o.inJustDecodeBounds = true
            read()
            o.inJustDecodeBounds = false
            o.inSampleSize = shrink(o.outWidth, o.outHeight, side)
            upright(ctx, uri, read()!!)
        }
        val out = ByteArrayOutputStream()
        b.compress(Bitmap.CompressFormat.JPEG, 78, out)
        Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
    } catch (e: Exception) { null }

    /** Before Android 10 a small picture lies as the camera saved it: turn it the way the phone was held. */
    private fun upright(ctx: Context, uri: Uri, b: Bitmap): Bitmap = try {
        val turn = turnFor(ctx.contentResolver.openInputStream(uri)!!.use { ExifInterface(it).getAttributeInt(ExifInterface.TAG_ORIENTATION, 0) })
        if (turn == 0) b else Bitmap.createBitmap(b, 0, 0, b.width, b.height, Matrix().apply { setRotate(turn.toFloat()) }, true)
    } catch (e: Exception) { b }

    private fun json(ctx: Context, p: Pic): JSONObject = JSONObject()
        .put("id", p.id.toString()).put("name", p.name).put("time", p.added * 1000).put("shot", p.shot).put("album", p.album)
        .apply { thumb(ctx, p.uri)?.let { put("thumb", it) } }

    /** The laptop asked for the list (it just linked, or opened the photos card). */
    fun sendList(ctx: Context) = bg.post {
        val svc = LinkService.instance ?: return@post
        if (!allowed(ctx)) { svc.send(JSONObject().put("t", "photos").put("allowed", false)); return@post }
        start(ctx)
        val pics = query(ctx, LIMIT)
        pics.firstOrNull()?.let { if (it.after(newest)) newest = it }
        val arr = JSONArray()
        pics.forEach { arr.put(json(ctx, it)) }
        svc.send(JSONObject().put("t", "photos").put("allowed", true).put("items", arr))
    }

    private fun announceNew(ctx: Context) {
        val svc = LinkService.instance ?: return
        if (LinkService.linkKind.isEmpty() || !allowed(ctx)) return
        val fresh = query(ctx, 5, after = newest).reversed()
        for (p in fresh) {
            newest = p
            svc.send(json(ctx, p).put("t", "photo_new"))
        }
    }

    /** Sends one full picture to the laptop, tagged so the laptop knows it asked for it. */
    fun sendFull(ctx: Context, id: String, req: String) = bg.post {
        val svc = LinkService.instance ?: return@post
        val n = id.toLongOrNull() ?: return@post
        val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, n)
        // deleted meanwhile, or your photos are no longer allowed
        val f = (if (allowed(ctx)) FileShare.open(ctx, uri) else null) ?: run { notComing(req).forEach { svc.send(it) }; return@post }
        val laptop = Pairing.current(ctx)?.second?.optString("name")?.ifEmpty { null } ?: "your laptop"
        var sent = ""
        var on: Link? = null
        val problem = FileShare.send(ctx, f, laptop, quiet = true) { msg ->
            if (msg.optString("t") == "file_start") { msg.put("req", req.take(40)); sent = msg.optString("id"); fetching[sent] = true; on = svc.currentLink() }
            svc.sendNow(msg, on)
        }
        if (problem != null) fetching.remove(sent)
    }
}

/** Whether a picture came after another one. Several can share a second; Android's numbers only ever go up. */
internal fun later(added: Long, id: Long, thanAdded: Long, thanId: Long) = added > thanAdded || (added == thanAdded && id > thanId)

/** How far to turn a picture clockwise, from what the camera wrote into it (the same turns newer Androids make themselves). */
internal fun turnFor(orientation: Int) = when (orientation) {
    ExifInterface.ORIENTATION_ROTATE_90 -> 90
    ExifInterface.ORIENTATION_ROTATE_180 -> 180
    ExifInterface.ORIENTATION_ROTATE_270 -> 270
    else -> 0
}

/** How many times smaller to read a picture for a preview: its long side comes out between [side] and twice that, like on newer Androids. */
internal fun shrink(w: Int, h: Int, side: Int): Int {
    var n = 1
    while (maxOf(w, h) / (n * 2) >= side) n *= 2
    return n
}

/** The answer for a picture that can't be sent: a file that stops as soon as it starts. Without it the laptop waits a minute. */
internal fun notComing(req: String): List<JSONObject> {
    val id = req.take(40)
    return listOf(JSONObject().put("t", "file_start").put("id", id).put("name", "the picture").put("size", 0).put("req", id),
        JSONObject().put("t", "file_cancel").put("id", id))
}
