package com.amak.phonebridge

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothHeadset
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import org.json.JSONObject

/**
 * Calls on the laptop's mic and speakers. The sound goes there over the cable or Wi-Fi ([CallWire]), or
 * from Android to Windows over Bluetooth, like to a headset. Of that way Nyx here only knows what Android
 * knows: whether Bluetooth is on, whether this laptop is paired, whether its hands-free link is up and
 * whether a call's sound is on it. It watches only while "Talk through this laptop" is on over there, and
 * tells the laptop whenever something changes, so either side can say exactly what's missing.
 */
object CallSound {
    enum class State { UNKNOWN, OFF, PLUG_IN, NO_NETWORK, WIRE_READY, WIRE_IN_USE, NOT_ALLOWED, BLUETOOTH_OFF, NOT_PAIRED, NOT_CONNECTED, READY, IN_USE }

    /** What Android shows right now. [wire]: the laptop wants calls over the cable or Wi-Fi; [helper]: and what that takes is running here; [net]: and this link is one of those; [wireOn]: and a call is on it. */
    data class Seen(val bluetooth: Boolean, val allowed: Boolean, val paired: Boolean, val linked: Boolean, val sound: Boolean, val name: String = "",
        val wire: Boolean = false, val helper: Boolean = false, val net: Boolean = true, val wireOn: Boolean = false)

    /** The laptop's own switch; null until it says (an older Nyx there never does). */
    @Volatile var wanted: Boolean? = null
        private set
    /** The laptop's name in Bluetooth lists. */
    @Volatile var laptop = ""
        private set
    @Volatile private var wire = false
    /** The row in Settings listens here (main thread). */
    var onChange: (() -> Unit)? = null

    private val main by lazy { Handler(Looper.getMainLooper()) }
    private var mac = ""
    private var headset: BluetoothHeadset? = null
    private var asking = false
    private var receiver: BroadcastReceiver? = null
    private var last = ""

    /** {t:"call_sound_ask"} from the laptop with that [id]: its switch, its Bluetooth address and its name, and whether calls are to come without Bluetooth ([byWire]). */
    fun ask(ctx: Context, id: String, on: Boolean, address: String, name: String, byWire: Boolean) {
        val app = ctx.applicationContext
        main.post {
            wanted = on
            wire = byWire && CallWire.possible
            mac = plain(address)
            laptop = name.take(100)
            last = ""
            if (!on || !wire) CallWire.sendHome(id) // nothing stays behind that nobody wants (another laptop's helper does)
            if (on) watch(app) else unwatch(app)
            // Android's headset side answers in a moment, and tells then: "not linked" would be a guess until it has
            if (asking) main.postDelayed({ tell(app) }, 2000) else tell(app)
        }
    }

    /** The helper came or went, or a call's sound did ([CallWire]). */
    fun changed(ctx: Context) {
        val app = ctx.applicationContext
        main.post { tell(app) }
    }

    /** The link to the laptop ended: nobody to tell, and nothing to watch for. */
    fun laptopGone(ctx: Context) {
        val app = ctx.applicationContext
        main.post { wanted = null; unwatch(app); onChange?.invoke() }
    }

    /** Only while the laptop wants it: Android's own news about Bluetooth and headsets. */
    @SuppressLint("UnspecifiedRegisterReceiverFlag") // older Android has no such flag
    private fun watch(app: Context) {
        proxy(app)
        if (receiver != null) return
        val r = object : BroadcastReceiver() {
            override fun onReceive(c: Context, i: Intent) {
                proxy(app) // Bluetooth just came on: ask for the headset side again
                tell(app)
            }
        }
        val f = IntentFilter().apply {
            addAction(BluetoothAdapter.ACTION_STATE_CHANGED)
            addAction(BluetoothDevice.ACTION_BOND_STATE_CHANGED)
            addAction(BluetoothHeadset.ACTION_CONNECTION_STATE_CHANGED)
            addAction(BluetoothHeadset.ACTION_AUDIO_STATE_CHANGED)
        }
        // (exported: these come from Android's Bluetooth, which isn't the same user as Android itself; no app may send them)
        if (Build.VERSION.SDK_INT >= 33) app.registerReceiver(r, f, Context.RECEIVER_EXPORTED) else app.registerReceiver(r, f)
        receiver = r
    }

    private fun unwatch(app: Context) {
        receiver?.let { try { app.unregisterReceiver(it) } catch (e: Exception) {} }
        receiver = null
        headset?.let { try { adapter(app)?.closeProfileProxy(BluetoothProfile.HEADSET, it) } catch (e: Exception) {} }
        headset = null
        asking = false
    }

    private fun adapter(c: Context): BluetoothAdapter? = c.getSystemService(BluetoothManager::class.java)?.adapter

    fun allowed(c: Context) = Build.VERSION.SDK_INT < 31 ||
        c.checkSelfPermission(android.Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED

    /** Android's view of headsets, which knows whether the laptop's hands-free link is up. */
    private fun proxy(app: Context) {
        val a = adapter(app) ?: return
        if (headset != null || asking || !allowed(app) || !a.isEnabled) return
        asking = try {
            a.getProfileProxy(app, object : BluetoothProfile.ServiceListener {
                override fun onServiceConnected(profile: Int, p: BluetoothProfile) {
                    main.post { asking = false; if (receiver != null) { headset = p as? BluetoothHeadset; tell(app) } else try { a.closeProfileProxy(profile, p) } catch (e: Exception) {} }
                }
                override fun onServiceDisconnected(profile: Int) { main.post { asking = false; headset = null; tell(app) } }
            }, BluetoothProfile.HEADSET)
        } catch (e: Exception) { false }
    }

    private fun plain(address: String) = address.lowercase().filter { it.isDigit() || it in 'a'..'f' }

    fun look(c: Context) = bluetooth(c).copy(wire = wire, helper = CallWire.ready, net = LinkService.onNetwork, wireOn = CallWire.on)

    @SuppressLint("MissingPermission") // looked at first
    private fun bluetooth(c: Context): Seen {
        val a = adapter(c)
        val on = a?.isEnabled == true
        if (a == null || !allowed(c)) return Seen(on, allowed(c), paired = false, linked = false, sound = false)
        return try {
            val h = headset
            // by its address; without one (its Bluetooth is off) by name, the connected one if an old pairing has the same
            val it = if (!on) null else a.bondedDevices.orEmpty().let { all ->
                all.firstOrNull { d -> mac.isNotEmpty() && plain(d.address) == mac }
                    ?: all.filter { d -> laptop.isNotEmpty() && d.name == laptop }.let { same ->
                        same.firstOrNull { d -> h?.getConnectionState(d) == BluetoothProfile.STATE_CONNECTED } ?: same.firstOrNull()
                    }
            }
            Seen(on, true, it != null,
                linked = it != null && h?.getConnectionState(it) == BluetoothProfile.STATE_CONNECTED,
                sound = it != null && h?.isAudioConnected(it) == true, name = a.name.orEmpty().take(100))
        } catch (e: SecurityException) { Seen(on, false, paired = false, linked = false, sound = false) }
    }

    private fun tell(app: Context) {
        onChange?.invoke()
        if (wanted != true) return
        val s = look(app)
        val o = JSONObject().put("t", "call_sound").put("bt", s.bluetooth).put("allowed", s.allowed).put("paired", s.paired)
            .put("linked", s.linked).put("sound", s.sound || s.wireOn).put("name", s.name).put("wireCan", CallWire.possible).put("wire", s.helper)
        val text = o.toString()
        if (text == last) return
        last = text
        LinkService.instance?.send(o)
    }

    /** Both sides together, in one word for the row. */
    fun state(wanted: Boolean?, s: Seen): State = when {
        wanted == null -> State.UNKNOWN
        !wanted -> State.OFF
        s.wireOn -> State.WIRE_IN_USE
        s.wire && s.helper -> if (s.net) State.WIRE_READY else State.NO_NETWORK
        s.wire && !(s.bluetooth && s.allowed && s.paired && s.linked) -> State.PLUG_IN // (until then Bluetooth will do, where it works)
        !s.bluetooth -> State.BLUETOOTH_OFF
        !s.allowed -> State.NOT_ALLOWED
        !s.paired -> State.NOT_PAIRED
        s.sound -> State.IN_USE
        s.linked -> State.READY
        else -> State.NOT_CONNECTED
    }

    fun label(s: State) = when (s) {
        State.UNKNOWN -> ""
        State.OFF -> "Off"
        State.PLUG_IN -> "Plug in"
        State.NO_NETWORK -> "Needs Wi-Fi"
        State.WIRE_READY -> "Ready"
        State.WIRE_IN_USE -> "In use"
        State.NOT_ALLOWED -> "Allow"
        State.BLUETOOTH_OFF -> "Bluetooth off"
        State.NOT_PAIRED -> "Pair"
        State.NOT_CONNECTED -> "Connect"
        State.READY -> "Ready"
        State.IN_USE -> "In use"
    }

    /** What's going on, and what to do about it. [debugging]: Android's USB debugging is on. */
    fun words(s: State, laptop: String, linked: Boolean, debugging: Boolean = true): String {
        val it = laptop.ifEmpty { "your laptop" }
        return when (s) {
            State.UNKNOWN -> if (linked) "The laptop needs the newest Nyx for this. Update it there, then come back." else "Link your laptop first, then come back."
            State.OFF -> "Calls can use the laptop's mic and speakers while this phone stays in your pocket."
            State.PLUG_IN -> (if (debugging) "Plug this phone into $it for a moment."
                else "First switch on USB debugging: in Android's settings open About phone and tap Build number seven times, then find USB debugging under Developer options. Then plug this phone into $it for a moment.") +
                " Nyx starts a small helper then, and from there on calls reach $it over Wi-Fi or the cable, without Bluetooth. Leave USB debugging on; when this phone has been restarted, plug it in once more. If nothing happens, the Calls page in Nyx on $it says what's missing."
            State.NO_NETWORK -> "Calls reach $it over Wi-Fi or the cable, and right now the two are linked over Bluetooth only. Put both on the same Wi-Fi, or plug this phone in and pick USB cable at the top right of Nyx on $it."
            State.WIRE_READY -> "Ready. Answer or dial on $it and you talk there. For a call you took on this phone, press Sound here on $it. It goes over Wi-Fi or the cable, so Bluetooth can stay off."
            State.WIRE_IN_USE -> "This call's sound is on $it. To take it back, tap Talk on the phone in Nyx's notification, or press To phone on $it."
            State.NOT_ALLOWED -> "Android hasn't let Nyx see Bluetooth yet (it calls that Nearby devices), so Nyx can't tell whether calls can reach $it."
            State.BLUETOOTH_OFF -> "Bluetooth is off on this phone, and calls reach $it over Bluetooth."
            State.NOT_PAIRED -> "This phone isn't paired with $it over Bluetooth yet. Tap Pair new device, pick $it, and check that both show the same code. On the laptop, keep Windows' Bluetooth settings open meanwhile."
            State.NOT_CONNECTED -> "Paired with $it, but not connected for calls. In Bluetooth settings tap $it. If it doesn't stay connected, open its settings there and switch on Phone calls."
            State.READY -> "Ready. Answer or dial on the laptop and you talk there. For a call you took on this phone, tap the sound button on the call screen and pick $it."
            State.IN_USE -> "This call's sound is on $it. To take it back, tap the sound button on the call screen and pick Phone."
        }
    }
}
