package com.amak.phonebridge

import android.Manifest
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.graphics.Bitmap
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
 * Recent photos and screenshots on the laptop. Only after you allow Nyx to see your photos
 * (Nyx > Photos on laptop). The laptop gets small previews of the newest pictures; a full
 * picture is sent only when you click it on the laptop. New screenshots are announced, so
 * the laptop can show them straight away.
 */
object PhotoShare {
    const val LIMIT = 30
    private val thread = HandlerThread("nyx-photos").apply { start() }
    private val bg = Handler(thread.looper)
    private var observer: ContentObserver? = null
    private var newest = 0L // DATE_ADDED (seconds) of the newest picture announced
    private val fetching = ConcurrentHashMap<String, Boolean>() // transfer ids of pictures the laptop asked for

    fun permission(): String =
        if (Build.VERSION.SDK_INT >= 33) Manifest.permission.READ_MEDIA_IMAGES else Manifest.permission.READ_EXTERNAL_STORAGE

    /** Full access, or (Android 14+) "Select photos": only the ones you picked. */
    fun allowed(ctx: Context): Boolean =
        ctx.checkSelfPermission(permission()) == PackageManager.PERMISSION_GRANTED ||
            (Build.VERSION.SDK_INT >= 34 &&
                ctx.checkSelfPermission(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) == PackageManager.PERMISSION_GRANTED)

    fun isFetch(id: String) = fetching.remove(id) != null

    fun start(ctx: Context) {
        if (observer != null || !allowed(ctx)) return
        val o = object : ContentObserver(bg) {
            override fun onChange(selfChange: Boolean) = announceNew(ctx)
        }
        try {
            ctx.contentResolver.registerContentObserver(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, true, o)
            observer = o
        } catch (e: Exception) {}
        bg.post { newest = query(ctx, 1).firstOrNull()?.added ?: 0L }
    }

    fun stop(ctx: Context) {
        observer?.let { try { ctx.contentResolver.unregisterContentObserver(it) } catch (e: Exception) {} }
        observer = null
    }

    private class Pic(val id: Long, val name: String, val added: Long, val shot: Boolean, val uri: Uri)

    private fun query(ctx: Context, limit: Int, after: Long = 0L): List<Pic> {
        val out = ArrayList<Pic>()
        val cols = arrayOf(MediaStore.Images.Media._ID, MediaStore.Images.Media.DISPLAY_NAME,
            MediaStore.Images.Media.DATE_ADDED,
            if (Build.VERSION.SDK_INT >= 29) MediaStore.Images.Media.RELATIVE_PATH else @Suppress("DEPRECATION") MediaStore.Images.Media.DATA)
        val where = if (after > 0) "${MediaStore.Images.Media.DATE_ADDED} > ?" else null
        val args = if (after > 0) arrayOf(after.toString()) else null
        try {
            ctx.contentResolver.query(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, cols, where, args,
                "${MediaStore.Images.Media.DATE_ADDED} DESC")?.use { c ->
                while (c.moveToNext() && out.size < limit) {
                    val id = c.getLong(0)
                    val name = c.getString(1) ?: "photo.jpg"
                    val path = c.getString(3).orEmpty()
                    val shot = path.contains("Screenshot", ignoreCase = true) || name.startsWith("Screenshot", ignoreCase = true)
                    out.add(Pic(id, name, c.getLong(2), shot,
                        ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id)))
                }
            }
        } catch (e: Exception) {}
        return out
    }

    private fun thumb(ctx: Context, uri: Uri): String? = try {
        val b: Bitmap = if (Build.VERSION.SDK_INT >= 29) ctx.contentResolver.loadThumbnail(uri, Size(320, 320), null)
        else {
            val o = android.graphics.BitmapFactory.Options().apply { inSampleSize = 8 }
            ctx.contentResolver.openInputStream(uri)!!.use { android.graphics.BitmapFactory.decodeStream(it, null, o)!! }
        }
        val out = ByteArrayOutputStream()
        b.compress(Bitmap.CompressFormat.JPEG, 78, out)
        Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
    } catch (e: Exception) { null }

    private fun json(ctx: Context, p: Pic): JSONObject = JSONObject()
        .put("id", p.id.toString()).put("name", p.name).put("time", p.added * 1000).put("shot", p.shot)
        .apply { thumb(ctx, p.uri)?.let { put("thumb", it) } }

    /** The laptop asked for the list (it just linked, or opened the photos card). */
    fun sendList(ctx: Context) = bg.post {
        val svc = LinkService.instance ?: return@post
        if (!allowed(ctx)) { svc.send(JSONObject().put("t", "photos").put("allowed", false)); return@post }
        start(ctx)
        val pics = query(ctx, LIMIT)
        pics.firstOrNull()?.let { if (it.added > newest) newest = it.added }
        val arr = JSONArray()
        pics.forEach { arr.put(json(ctx, it)) }
        svc.send(JSONObject().put("t", "photos").put("allowed", true).put("items", arr))
    }

    private fun announceNew(ctx: Context) {
        val svc = LinkService.instance ?: return
        if (LinkService.linkKind.isEmpty() || !allowed(ctx)) return
        val fresh = query(ctx, 5, after = newest).reversed()
        for (p in fresh) {
            newest = maxOf(newest, p.added)
            svc.send(json(ctx, p).put("t", "photo_new"))
        }
    }

    /** Sends one full picture to the laptop, tagged so the laptop knows it asked for it. */
    fun sendFull(ctx: Context, id: String, req: String) = bg.post {
        val svc = LinkService.instance ?: return@post
        val n = id.toLongOrNull() ?: return@post
        if (!allowed(ctx)) return@post
        val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, n)
        val f = FileShare.open(ctx, uri) ?: return@post
        val laptop = Pairing.current(ctx)?.second?.optString("name")?.ifEmpty { null } ?: "your laptop"
        FileShare.send(ctx, f, laptop, quiet = true) { msg ->
            if (msg.optString("t") == "file_start") { msg.put("req", req.take(40)); fetching[msg.optString("id")] = true }
            svc.sendNow(msg)
        }
    }
}
