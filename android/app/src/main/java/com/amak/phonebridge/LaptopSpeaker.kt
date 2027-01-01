package com.amak.phonebridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.media.AudioAttributes
import android.media.AudioFocusRequest
import android.media.AudioManager
import android.net.wifi.WifiManager
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.widget.Toast
import org.json.JSONObject

/**
 * The laptop's sound on this phone: beside its second screen, or on its own, with this phone as the laptop's speaker.
 * Each program there plays here or there: with its window, all of them, or as you chose for that one. The laptop
 * keeps those choices and says how it stands ([State]). Everything here runs on the main thread.
 */
object LaptopSpeaker {
    const val NOTIF_ID = 4723
    private const val CHANNEL = "laptop_sound"

    /** A program playing on the laptop. [set]: "auto", "phone" or "laptop". */
    data class App(val id: String, val name: String, val here: Boolean, val set: String, val call: Boolean, val kept: Boolean = false, val silent: Boolean = false) {
        val where get() = when (val s = short) { "In a call", "Can't be sent" -> "$s: stays on the laptop"; "Volume is at 0" -> "Its own volume is at 0"; else -> s }
        /** The same where there's little room. ([kept]: the program doesn't let its sound be sent. [silent]: it's turned down to 0 in the program itself.) */
        val short get() = if (here) "Here" else if (call) "In a call" else if (kept) "Can't be sent" else if (silent) "Volume is at 0" else "On the laptop"
        /** The next choice when it's tapped. */
        val next get() = when (set) { "auto" -> "phone"; "phone" -> "laptop"; else -> "auto" }
        val choice get() = when (set) { "phone" -> "Here"; "laptop" -> "Laptop"; else -> "Auto" }
    }

    /** [way]: "window", "phone" or "laptop". Without [split] that Windows can't tell programs apart, and all of it plays on both. */
    data class State(val way: String, val split: Boolean, val apps: List<App>) {
        /** As chosen, nothing that runs there plays here. */
        val off get() = split && way == "laptop" && apps.none { it.set == "phone" }
    }

    fun read(m: JSONObject): State {
        val a = m.optJSONArray("apps")
        return State(
            m.optString("way").takeIf { it in listOf("window", "phone", "laptop") } ?: "window",
            m.optBoolean("split", true),
            (0 until minOf(a?.length() ?: 0, 24)).mapNotNull { a?.optJSONObject(it) }.filter { it.optString("id").isNotEmpty() }.map {
                App(it.optString("id").take(260), it.optString("name").ifBlank { it.optString("id") }.take(60), it.optBoolean("phone"),
                    it.optString("set").takeIf { s -> s == "phone" || s == "laptop" } ?: "auto", it.optBoolean("call"), it.optBoolean("kept"), it.optBoolean("silent"))
            })
    }

    private val main by lazy { Handler(Looper.getMainLooper()) }
    private var sound: ScreenSound? = null
    private var focus: AudioFocusRequest? = null
    private var awake: PowerManager.WakeLock? = null
    private var wifi: WifiManager.WifiLock? = null
    private var againAt = 0L
    private var again: Runnable? = null
    private var plays = false
    private var bringing = false // turned on by hand: the laptop has to let something play here
    private var wanted = false // not turned off since it last played

    /** How the laptop shares its sound out. Null: nothing plays, or its Nyx is older than that. */
    var state: State? = null
        private set
    /** This phone is the laptop's speaker, second screen or not. */
    var listening = false
        private set
    val on get() = sound != null
    /** On, and the laptop is set to play something here. */
    val here get() = on && state?.off != true
    /** A call has the laptop's sound: it comes back here by itself afterwards. */
    var paused = false
        private set
    var muted = false
        set(v) { field = v; sound?.muted = v; changed() }

    /** Told whenever something above changed. */
    val watchers = LinkedHashSet<() -> Unit>()
    private fun changed() = watchers.toList().forEach { it() }
    /** Says why it ended, on a screen that has a place for it. */
    var say: ((String) -> Unit)? = null

    // ------------------------------------------------------------ on and off

    fun start(c: Context) = begin(c, keepMuted = false)

    /** Turned on by hand: also when everything was set to play on the laptop. */
    fun turnOn(c: Context) {
        if (muted) muted = false
        if (on) bringHere() else { start(c); bringing = true }
    }

    private fun bringHere() { if (state?.off == true) chooseWay("window") }

    private fun begin(c: Context, keepMuted: Boolean) {
        if (sound != null) return
        val app = c.applicationContext
        lateinit var s: ScreenSound
        s = ScreenSound(listening, { heard -> main.post { if (sound === s) takeFocus(app, heard) } }) { why ->
            main.post { if (sound === s) ended(app, why) }
        }
        sound = s
        paused = false
        wanted = true
        muted = keepMuted && muted
        if (listening) stayAwake(app)
        s.start()
        notify(app)
        changed()
    }

    /** As the speaker, the phone's screen may go dark meanwhile. */
    private fun stayAwake(app: Context) {
        if (awake != null) return
        awake = app.getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "nyx:speaker").also { it.acquire(12 * 60 * 60 * 1000L) }
        wifi = WifiAwake.take(app, "nyx:speaker", screenOff = true)
    }

    /** Silent, but still the laptop's speaker if it was: a call on the laptop has its sound for a while. */
    fun rest(c: Context) {
        val was = sound ?: return
        sound = null
        was.stop()
        state = null
        bringing = false
        try { awake?.let { if (it.isHeld) it.release() } } catch (e: Exception) {}
        awake = null
        WifiAwake.give(wifi)
        wifi = null
        takeFocus(c.applicationContext, false)
        try { c.getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
        changed()
    }

    /** Off, for the second screen too. */
    fun off(c: Context, tell: Boolean = true) {
        listening = false
        paused = false
        wanted = false
        if (tell) LinkService.instance?.send(JSONObject().put("t", "screen_audio_stop")) // (first: or the laptop takes it for a hiccup)
        rest(c)
        if (muted) muted = false
        changed()
    }

    /** The second screen is over: its sound too, unless this phone is the speaker anyway. */
    fun screenOver(c: Context) {
        if (!listening) { paused = false; wanted = false; rest(c) }
        if (muted) muted = false // (its Mute button is gone with it)
    }

    /** The link ended: the laptop forgets that it wanted to go on here after its call. */
    fun linkGone(c: Context) = main.post { if (paused) off(c, tell = false) }

    /** This phone becomes the laptop's speaker, or no longer is. */
    fun listen(c: Context, want: Boolean, tell: Boolean = true) {
        if (want == listening && (on || !want)) return
        listening = want
        if (!want && !ScreenActivity.showing) paused = false
        if (want && !on) { againAt = 0; start(c); return } // (it tells the laptop where to send, and that it's for this)
        sound?.listen = want
        if (tell || want) LinkService.instance?.send(JSONObject().put("t", "listen").put("on", want))
        if (!want && !ScreenActivity.showing) rest(c) else if (want) { stayAwake(c.applicationContext); notify(c.applicationContext) }
        else try { c.getSystemService(NotificationManager::class.java).cancel(NOTIF_ID) } catch (e: Exception) {}
        changed()
    }

    private fun ended(app: Context, why: String) {
        val now = SystemClock.elapsedRealtime()
        // a hiccup on the way: once more, unless the laptop said goodbye meanwhile (or never came: an older Nyx there)
        val retry = listening && sound?.reached == true && LinkService.linkKind.isNotEmpty() && (againAt == 0L || now - againAt > 60_000)
        // with its screen dark the phone would nap over it
        if (retry) app.getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "nyx:speaker").acquire(5_000)
        rest(app)
        if (retry) {
            againAt = now
            again = Runnable { again = null; if (listening && !on) begin(app, keepMuted = true) }.also { main.postDelayed(it, 2_000) }
            return
        }
        val was = listening
        listening = false
        say?.invoke(why) ?: if (was) Toast.makeText(app, why, Toast.LENGTH_LONG).show() else Unit
        changed()
    }

    // ------------------------------------------------------------ from the laptop

    fun onLaptop(c: Context, m: JSONObject) = main.post {
        when (m.optString("t")) {
            "screen_sound_state" -> if (on) {
                state = read(m)
                // (the first one comes before the laptop has looked at what runs: a program that you sent here may be among it)
                if (bringing) { bringing = false; main.postDelayed({ bringHere() }, 1_500) }
                changed()
            }
            "screen_sound" -> if (!m.optBoolean("on")) {
                // that was no hiccup, then: it wants quiet, for now
                again?.let { main.removeCallbacks(it) }
                again = null
                againAt = 0
                paused = wanted && m.optString("why") == "call"
                rest(c)
                changed()
            } else if (listening || ScreenActivity.showing) begin(c, keepMuted = true)
            "listen" -> listen(c, m.optBoolean("on"), tell = false)
        }
    }

    // ------------------------------------------------------------ your choices

    fun chooseWay(way: String) { LinkService.instance?.send(JSONObject().put("t", "screen_sound_set").put("way", way)) }
    fun choose(app: App, to: String) { LinkService.instance?.send(JSONObject().put("t", "screen_sound_set").put("app", app.id).put("to", to)) }

    // ------------------------------------------------------------ beside this phone's own sound

    /** Pauses the phone's own music, and steps aside for calls: only while something from the laptop is really heard here. */
    private fun takeFocus(app: Context, take: Boolean) {
        val audio = app.getSystemService(AudioManager::class.java)
        plays = take
        if (!take) {
            focus?.let { audio.abandonAudioFocusRequest(it) }
            focus = null
            sound?.held = false
            return
        }
        if (focus != null) return
        // for a while: the phone's own music goes on by itself once the laptop is quiet again
        lateinit var f: AudioFocusRequest
        f = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT)
            .setAcceptsDelayedFocusGain(true)
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build())
            .setOnAudioFocusChangeListener({ change ->
                if (focus === f) {
                    sound?.held = change == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT
                    if (change == AudioManager.AUDIOFOCUS_LOSS) { focus = null; sound?.let { besideOwn(audio, it) } }
                }
            }, main).build()
        focus = f
        when (audio.requestAudioFocus(f)) {
            AudioManager.AUDIOFOCUS_REQUEST_GRANTED -> sound?.held = false
            AudioManager.AUDIOFOCUS_REQUEST_DELAYED -> sound?.held = true // a call: told when it's over
            else -> { // not now. In a call it stays quiet, and asks again
                focus = null
                sound?.held = audio.mode != AudioManager.MODE_NORMAL
                val s = sound
                main.postDelayed({ if (plays && s != null && sound === s) takeFocus(app, true) }, 2_000)
            }
        }
    }

    /** You started something on the phone as well: both play then. Android no longer says when a call comes, so it's looked for. */
    private fun besideOwn(audio: AudioManager, s: ScreenSound) {
        if (!plays || sound !== s || focus != null) return
        s.held = audio.mode != AudioManager.MODE_NORMAL
        main.postDelayed({ besideOwn(audio, s) }, 2_000)
    }

    /** Whoever picks the phone up has to see why it plays, and how to stop it. */
    private fun notify(app: Context) {
        if (!listening || !on) return
        val nm = app.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Laptop sound here", NotificationManager.IMPORTANCE_LOW))
        val stop = PendingIntent.getBroadcast(app, 48, Intent(app, StopReceiver::class.java), PendingIntent.FLAG_IMMUTABLE)
        val open = PendingIntent.getActivity(app, 48, Intent(app, MainActivity::class.java).putExtra(OPEN, true).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = Live.dress(app, Notification.Builder(app, CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_nyx)
            .setContentTitle("Your laptop's sound plays here")
            .setContentText("Tap to choose what plays where.")
            .setContentIntent(open)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, "Stop", stop).build()), Live.SHARE, "Laptop").build()
        try { nm.notify(NOTIF_ID, n) } catch (e: Exception) {}
    }

    const val OPEN = "laptop_sound"

    /** "Stop" on that notification. */
    class StopReceiver : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) = listen(c.applicationContext, false)
    }
}
