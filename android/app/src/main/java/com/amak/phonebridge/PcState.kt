package com.amak.phonebridge

import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import org.json.JSONObject

/**
 * The laptop as Home shows it: volume, brightness, battery, processor and memory. The laptop
 * sends these only while a screen here asks (it's told again every 20 seconds, and stops by
 * itself after 45), so nothing runs on either side while you're not looking.
 */
object PcState {
    /** -1 is "the laptop doesn't say". */
    data class State(val volume: Int = -1, val muted: Boolean = false, val brightness: Int = -1, val battery: Int = -1,
                     val charging: Boolean = false, val cpu: Int = -1, val memory: Int = -1, val memText: String = "",
                     val top: List<Pair<String, Int>> = emptyList(), val control: Boolean = true, val files: Boolean = false)

    fun parse(o: JSONObject): State {
        fun pct(k: String) = if (o.has(k)) o.optInt(k, -1).coerceIn(-1, 100) else -1
        val top = o.optJSONArray("top")
        val used = o.optDouble("memUsed", 0.0)
        val total = o.optDouble("memTotal", 0.0)
        return State(pct("vol"), o.optBoolean("muted"), pct("bright"), pct("battery"), o.optBoolean("charging"), pct("cpu"), pct("mem"),
            if (total > 0) "%.1f of %.0f GB".format(used, total) else "",
            (0 until minOf(top?.length() ?: 0, 3)).mapNotNull { top!!.optJSONObject(it) }.map { it.optString("n").take(40) to it.optInt("cpu").coerceIn(0, 100) },
            o.optBoolean("control", true), o.optBoolean("files"))
    }

    @Volatile var state: State? = null
        private set

    /** The laptop's Focus: nothing from this phone pops up there. [until] 0: until it's ended. */
    data class Focus(val on: Boolean = false, val until: Long = 0, val byPhone: Boolean = false, val held: Int = 0, val follow: Boolean = true)

    fun parseFocus(o: JSONObject) = Focus(o.optBoolean("on"), o.optLong("until", 0).coerceAtLeast(0), o.optBoolean("byPhone"), o.optInt("held").coerceIn(0, 100000),
        o.optBoolean("follow", true))

    @Volatile var focus = Focus()
        private set
    /** Find laptop is ringing it right now. */
    @Volatile var ringing = false
        private set
    /** Main thread. */
    var onChange: (() -> Unit)? = null
    /** "Allow control from the phone" is off on the laptop. */
    var onRefused: (() -> Unit)? = null

    private val main by lazy { Handler(Looper.getMainLooper()) }
    private var watching = false
    private var stats = false
    private val again = object : Runnable {
        override fun run() {
            if (!watching) return
            ask(true)
            main.postDelayed(this, 20_000)
        }
    }

    private fun ask(on: Boolean) { LinkService.instance?.send(JSONObject().put("t", "pc_watch").put("on", on).put("stats", stats)) }

    fun watch(on: Boolean, withStats: Boolean = stats) {
        if (on == watching && withStats == stats) return
        stats = withStats
        watching = on
        main.removeCallbacks(again)
        if (on) again.run() else ask(false)
    }

    /** The laptop linked while a screen was already looking. */
    fun linked() = main.post { if (watching) { main.removeCallbacks(again); again.run() } }

    fun gone() = main.post { state = null; ringing = false; focus = Focus(); onChange?.invoke(); FocusTile.refresh() }

    fun onMessage(o: JSONObject) {
        when (o.optString("t")) {
            "pc_state" -> { val s = parse(o); main.post { state = s; onChange?.invoke() } }
            "pc_find" -> main.post {
                ringing = o.optBoolean("on")
                main.removeCallbacks(noAnswer)
                main.removeCallbacks(quiet)
                if (ringing) main.postDelayed(quiet, 31_000) // it stops by itself, also when the link drops meanwhile
                onChange?.invoke()
            }
            "focus" -> { val f = parseFocus(o); main.post { focus = f; onChange?.invoke(); FocusTile.refresh() } }
            "remote_off" -> main.post { ringing = false; main.removeCallbacks(noAnswer); onRefused?.invoke(); onChange?.invoke() }
        }
    }

    // a finger on a slider sends many values; the link gets about 12 a second, and always the last one
    private val lastSent = HashMap<String, Long>()
    private val waiting = HashMap<String, Int>()

    fun set(what: String, value: Int) {
        val now = SystemClock.uptimeMillis()
        val wait = 80 - (now - (lastSent[what] ?: 0))
        val queued = waiting.put(what, value) != null
        if (wait <= 0) flush(what)
        else if (!queued) main.postDelayed({ flush(what) }, wait)
    }

    private fun flush(what: String) {
        val v = waiting.remove(what) ?: return
        lastSent[what] = SystemClock.uptimeMillis()
        LinkService.instance?.send(JSONObject().put("t", "pc_set").put("what", what).put("value", v))
        // what the slider says now is the truth until the laptop says otherwise
        state = when (what) {
            "volume" -> state?.copy(volume = v, muted = if (v > 0) false else state?.muted == true)
            "brightness" -> state?.copy(brightness = v)
            "mute" -> state?.copy(muted = v != 0)
            else -> state
        }
    }

    /** It was asked to ring and said nothing. */
    var onSilent: (() -> Unit)? = null
    private val noAnswer = Runnable { onSilent?.invoke() }
    private val quiet = Runnable { ringing = false; onChange?.invoke() }

    /** Starts the laptop's Focus for [mins] minutes (0: until it's ended), or ends it. False when it isn't linked. */
    fun setFocus(on: Boolean, mins: Int = 60): Boolean {
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) return false
        svc.send(JSONObject().put("t", "focus_set").put("on", on).put("mins", mins))
        return true
    }

    /** Rings the laptop out loud (30 seconds at most), or stops it. False when it isn't linked. */
    fun find(on: Boolean): Boolean {
        val svc = LinkService.instance
        if (svc == null || LinkService.linkKind.isEmpty()) return false
        svc.send(JSONObject().put("t", "pc_find").put("on", on))
        main.removeCallbacks(noAnswer)
        if (on) main.postDelayed(noAnswer, 4_000) else { ringing = false; main.removeCallbacks(quiet) }
        onChange?.invoke()
        return true
    }
}
