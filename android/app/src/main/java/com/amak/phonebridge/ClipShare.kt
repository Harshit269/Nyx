package com.amak.phonebridge

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.os.Build
import android.os.Handler
import android.os.Looper
import org.json.JSONObject

/**
 * Shared clipboard: text copied on the laptop lands on the phone's clipboard, and text copied
 * on the phone goes to the laptop's. Plain text only, over the same encrypted link as everything else.
 *
 * Android 10+ only lets the app in front read the clipboard, so phone -> laptop happens when Nyx
 * can see it: when Nyx is opened, from the "Send clipboard" button (notification or quick setting),
 * or by sharing text to Nyx. Laptop -> phone is always automatic (any app may write the clipboard).
 */
object ClipShare {
    const val LABEL = "Nyx"
    const val MAX_CHARS = 100_000

    /** The laptop's "Share clipboard" setting, from laptop_info / clip_on. */
    @Volatile var laptopWants = true

    /** The last text that crossed the link either way, so a copy never bounces back. */
    @Volatile private var last = ""

    private val main = Handler(Looper.getMainLooper())

    /** Text worth sending, or null: empty, too big, or already shared. */
    fun clean(text: CharSequence?): String? {
        val s = text?.toString() ?: return null
        if (s.isBlank() || s.length > MAX_CHARS) return null
        return s
    }

    /** The laptop copied something: put it on the phone's clipboard. */
    fun fromLaptop(ctx: Context, text: String) {
        val s = clean(text) ?: return
        last = s
        main.post {
            try {
                val cm = ctx.getSystemService(ClipboardManager::class.java) ?: return@post
                cm.setPrimaryClip(ClipData.newPlainText(LABEL, s))
            } catch (e: Exception) {
            }
        }
    }

    /**
     * The phone's clipboard text, when Android lets Nyx read it and it isn't marked sensitive
     * (password managers mark what they copy, and that never leaves the phone).
     */
    fun read(ctx: Context): String? = try {
        val cm = ctx.getSystemService(ClipboardManager::class.java)
        val clip = cm?.primaryClip
        if (clip == null || clip.itemCount == 0 || sensitive(clip.description)) null
        else clean(clip.getItemAt(0).coerceToText(ctx))
    } catch (e: Exception) { null }

    private fun sensitive(d: ClipDescription?): Boolean {
        val extras = d?.extras ?: return false
        return extras.getBoolean("android.content.extra.IS_SENSITIVE", false) ||
            (Build.VERSION.SDK_INT >= 33 && extras.getBoolean(ClipDescription.EXTRA_IS_SENSITIVE, false))
    }

    enum class Result { SENT, NOTHING, SAME, NO_LINK, OFF }

    /**
     * Sends text to the laptop's clipboard. With [onlyIfNew], text that already crossed
     * the link (either way) is skipped quietly.
     */
    fun send(text: String?, onlyIfNew: Boolean): Result {
        val s = clean(text) ?: return Result.NOTHING
        if (onlyIfNew && s == last) return Result.SAME
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) return Result.NO_LINK
        if (!laptopWants) return Result.OFF
        last = s
        svc.send(JSONObject().put("t", "clip").put("text", s))
        return Result.SENT
    }

    /** Reads the clipboard and sends it if it's new. Call while Nyx is in front. */
    fun sendCurrent(ctx: Context, onlyIfNew: Boolean): Result = send(read(ctx), onlyIfNew)

    /** Words for a toast after the user asked to send. */
    fun say(r: Result): String = when (r) {
        Result.SENT, Result.SAME -> "Copied to your laptop"
        Result.NOTHING -> "There's no text on your clipboard."
        Result.NO_LINK -> "Your laptop isn't linked. Open Nyx and turn Bridge on, with the laptop on the same Wi-Fi."
        Result.OFF -> "Shared clipboard is off on your laptop (Nyx > Settings)."
    }

    private var listener: ClipboardManager.OnPrimaryClipChangedListener? = null

    /**
     * Copies are sent the moment they happen where Android allows it: on Android 9 and older,
     * and on newer phones while Nyx is the app in front.
     */
    fun listen(ctx: Context) {
        if (listener != null) return
        val cm = ctx.getSystemService(ClipboardManager::class.java) ?: return
        val l = ClipboardManager.OnPrimaryClipChangedListener {
            try {
                val clip = cm.primaryClip
                if (clip?.description?.label == LABEL) return@OnPrimaryClipChangedListener // ours, from the laptop
            } catch (e: Exception) {
            }
            sendCurrent(ctx, onlyIfNew = true)
        }
        listener = l
        main.post { try { cm.addPrimaryClipChangedListener(l) } catch (e: Exception) {} }
    }

    fun stopListening(ctx: Context) {
        val l = listener ?: return
        listener = null
        try { ctx.getSystemService(ClipboardManager::class.java)?.removePrimaryClipChangedListener(l) } catch (e: Exception) {}
    }
}
