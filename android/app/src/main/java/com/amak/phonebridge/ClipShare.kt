package com.amak.phonebridge

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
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

    /** The last text that crossed the link either way, so a copy never bounces back, and when it did. */
    @Volatile private var last = ""
    @Volatile private var lastAt = 0L

    private fun crossed(text: String) { last = text; lastAt = SystemClock.elapsedRealtime() }

    private val main by lazy { Handler(Looper.getMainLooper()) }

    /** Text worth sending, or null: empty or too big. */
    fun clean(text: CharSequence?): String? {
        val s = text?.toString() ?: return null
        if (s.isBlank() || s.length > MAX_CHARS) return null
        return s
    }

    /** The laptop copied something: put it on the phone's clipboard. */
    fun fromLaptop(ctx: Context, text: String) {
        val s = clean(text) ?: return
        crossed(s)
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
    private fun read(clip: ClipData?, ctx: Context): String? =
        if (clip == null || clip.itemCount == 0) null else clip.getItemAt(0).coerceToText(ctx)?.toString()

    private fun sensitive(d: ClipDescription?): Boolean {
        val extras = d?.extras ?: return false
        return extras.getBoolean("android.content.extra.IS_SENSITIVE", false) ||
            (Build.VERSION.SDK_INT >= 33 && extras.getBoolean(ClipDescription.EXTRA_IS_SENSITIVE, false))
    }

    enum class Result { SENT, NOTHING, PRIVATE, TOO_LONG, SAME, NO_LINK, OFF }

    /**
     * Nothing new: the laptop's text just put here, one copy that Android reports twice, or what has been lying
     * there all along. But the same text [copied] again later is new: the laptop may hold something else by then.
     */
    internal fun isEcho(text: String, last: String, since: Long, copied: Boolean) = text == last && (!copied || since < 2000)

    /**
     * Sends text to the laptop's clipboard. With [onlyIfNew], text that already crossed
     * the link (either way) is skipped quietly. [copied]: this very moment, not some time ago.
     */
    fun send(text: String?, onlyIfNew: Boolean, copied: Boolean = false): Result {
        val s = clean(text) ?: return if (text.isNullOrBlank()) Result.NOTHING else Result.TOO_LONG
        if (onlyIfNew && isEcho(s, last, SystemClock.elapsedRealtime() - lastAt, copied)) return Result.SAME
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) return Result.NO_LINK
        if (!laptopWants) return Result.OFF
        crossed(s)
        svc.send(JSONObject().put("t", "clip").put("text", s))
        return Result.SENT
    }

    /** Reads the clipboard and sends it if it's new. Call while Nyx is in front. */
    fun sendCurrent(ctx: Context, onlyIfNew: Boolean, copied: Boolean = false): Result = try {
        val clip = ctx.getSystemService(ClipboardManager::class.java)?.primaryClip
        if (sensitive(clip?.description)) Result.PRIVATE else send(read(clip, ctx), onlyIfNew, copied)
    } catch (e: Exception) { Result.NOTHING }

    /** Words for a toast after the user asked to send. */
    fun say(r: Result): String = when (r) {
        Result.SENT, Result.SAME -> "Copied to your laptop"
        Result.NOTHING -> "There's no text on your clipboard."
        Result.PRIVATE -> "Not sent: it's marked as private, like a password."
        Result.TOO_LONG -> "That text is too long for the clipboard. Send it as a file."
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
            sendCurrent(ctx, onlyIfNew = true, copied = true)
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
