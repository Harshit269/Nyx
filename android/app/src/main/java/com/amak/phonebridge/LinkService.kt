package com.amak.phonebridge

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothServerSocket
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.provider.ContactsContract
import android.provider.Telephony
import android.telecom.TelecomManager
import android.telephony.SmsManager
import android.telephony.TelephonyManager
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedInputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.util.UUID
import java.util.concurrent.Executors
import kotlin.concurrent.thread

/**
 * Foreground service that waits for the Nyx desktop app on two doors at once:
 * a Bluetooth RFCOMM channel, and (while on Wi-Fi) a TCP port that the laptop finds
 * through a UDP beacon. Speaks newline-delimited JSON; Wi-Fi lines are AES-GCM sealed
 * after a mutual handshake with the secret this phone got when it paired over Bluetooth.
 */
@SuppressLint("MissingPermission")
class LinkService : Service() {

    companion object {
        val APP_UUID: UUID = UUID.fromString("8f2b6c1e-5d3a-4e7b-9c41-2a6d0b7e9f13")
        const val CHANNEL = "bridge"
        const val TCP_PORT = 47823
        const val BEACON_PORT = 47824
        const val APPROVE_CHANNEL = "approve"
        const val APPROVAL_ID = 7

        @Volatile
        var instance: LinkService? = null

        @Volatile
        var status: String = "stopped"

        /** Linked over the network or the USB cable: what the screen, camera, mic and sound streams need. */
        val onNetwork get() = linkKind == "Wi-Fi" || linkKind == "USB"

        /** "Wi-Fi", "USB" or "Bluetooth" while linked, else empty. */
        @Volatile
        var linkKind: String = ""

        /** The name you gave the phone in Settings ("Sam's Pixel 9"), else make + model. The laptop lists it by this. */
        fun deviceName(c: Context): String {
            val user = try { android.provider.Settings.Global.getString(c.contentResolver, "device_name") } catch (e: Exception) { null }
            return if (!user.isNullOrBlank()) user else Build.MANUFACTURER + " " + Build.MODEL
        }

        /** The control screen listens here for pc_result / power_log / link changes (main thread). */
        @Volatile
        var onLaptopEvent: ((JSONObject) -> Unit)? = null
    }

    @Volatile private var running = false
    @Volatile private var btServer: BluetoothServerSocket? = null
    @Volatile private var tcpServer: ServerSocket? = null
    @Volatile private var link: Link? = null
    @Volatile private var linkLaptop: String = ""
    private val main = Handler(Looper.getMainLooper())
    private val io = Executors.newSingleThreadExecutor()
    private val callNames = CallNames() // who a call is with (main thread only)
    private var callLogWatch: android.database.ContentObserver? = null
    private val askLog = Runnable { askCallLog() }

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            try {
                when (i.action) {
                    TelephonyManager.ACTION_PHONE_STATE_CHANGED -> onPhoneState(i)
                    Telephony.Sms.Intents.SMS_RECEIVED_ACTION -> onSmsReceived(i)
                }
            } catch (e: Exception) {
            }
        }
    }

    private val netWatch = object : android.net.ConnectivityManager.NetworkCallback() {
        override fun onAvailable(n: android.net.Network) = Announce.hurry()
        override fun onLost(n: android.net.Network) {
            Announce.hurry()
            // Wi-Fi switched off: a Wi-Fi link is gone for sure, so say so now instead of in ~80 s
            main.postDelayed({
                val l = link
                if (l != null && l.kind == "Wi-Fi") thread(name = "wifi-check") { if (wifiIp().isEmpty() && link === l) l.close() }
            }, 3000)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        AudioCapture.restoreIfLeftMuted(this)
        FindPhone.restoreIfLeft(this)
        Live.clearLeftovers(this)
        NyxWidget.refresh(this)
        if (!MirrorService.running) ControlSwitch.set(this, false) // off (and unlisted) unless mirroring right now
        // switched on by hand before Nyx could manage it: keep it there for them
        if (!ControlSwitch.canToggle(this) && ControlService.enabled(this)) ControlSwitch.present(this, true)
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(
            NotificationChannel(CHANNEL, "Nyx link", NotificationManager.IMPORTANCE_LOW)
        )
        // Nyx may have ended in the middle of a call or of showing the screen: nothing goes to the laptop now
        nm.cancel(CallWire.NOTIF_ID)
        nm.cancel(ScreenWire.NOTIF_ID)
        nm.cancel(LaptopSpeaker.NOTIF_ID)
        // "Send clipboard": opens an invisible screen for a moment, since only the app in front may read it
        val clipPi = android.app.PendingIntent.getActivity(this, 11,
            Intent(this, ClipActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            android.app.PendingIntent.FLAG_IMMUTABLE)
        val n = Notification.Builder(this, CHANNEL)
            .setContentTitle("Nyx is running")
            .setContentText("Links to your laptop over Wi-Fi or Bluetooth")
            .setSmallIcon(R.drawable.ic_stat_nyx)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(
                android.graphics.drawable.Icon.createWithResource(this, R.drawable.ic_stat_nyx), "Send clipboard", clipPi).build())
            .build()
        try {
            if (Build.VERSION.SDK_INT >= 29) {
                startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
            } else {
                startForeground(1, n)
            }
        } catch (e: Exception) {
            // Android won't have it just now: stop quietly rather than crash at every restart of the phone
            android.util.Log.w("Nyx", "bridge: " + e.javaClass.simpleName)
            stopSelf()
        }

        val f = IntentFilter()
        f.addAction(TelephonyManager.ACTION_PHONE_STATE_CHANGED)
        f.addAction(Telephony.Sms.Intents.SMS_RECEIVED_ACTION)
        f.priority = 999
        if (Build.VERSION.SDK_INT >= 33) {
            registerReceiver(receiver, f, Context.RECEIVER_EXPORTED)
        } else {
            registerReceiver(receiver, f)
        }

        running = true
        thread(name = "lock-pairings") { try { Pairing.lock(this) } catch (e: Exception) {} }
        try { getSystemService(android.net.ConnectivityManager::class.java).registerDefaultNetworkCallback(netWatch) } catch (e: Exception) {}
        ClipShare.listen(this)
        MediaWatch.start(this)
        PhotoShare.start(this)
        ClipAuto.start(this, inFront = false)
        Pairing.phoneId(this)
        thread(name = "bridge-accept") { acceptLoop() }
        thread(name = "wifi-accept") { wifiAcceptLoop() }
        thread(name = "usb-accept") { usbAcceptLoop() }
        thread(name = "wifi-beacon") { beaconLoop() }
        // change the wallpaper and the laptop's phone card follows
        if (Build.VERSION.SDK_INT >= 27) try {
            val l = android.app.WallpaperManager.OnColorsChangedListener { _, _ -> sendWallpaper() }
            android.app.WallpaperManager.getInstance(this).addOnColorsChangedListener(l, main)
            wallpaperListener = l
        } catch (e: Exception) {
        }
    }

    private var wallpaperListener: Any? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int = START_STICKY

    @Volatile private var noControlAt = 0L

    /**
     * A click from the laptop arrived but the control service isn't running (switched off,
     * not started yet, or Android stopped it): tell the laptop, so it says so instead of the
     * click just vanishing, and try switching it on again where Nyx may.
     */
    private fun noControl() {
        val now = android.os.SystemClock.elapsedRealtime()
        if (now - noControlAt < 3000) return
        noControlAt = now
        if (MirrorService.running && ControlSwitch.canToggle(this)) ControlSwitch.set(this, true)
        send(JSONObject().put("t", "mirror_no_control").put("canFix", ControlSwitch.canToggle(this)))
    }

    fun currentLink(): Link? = link

    /** Ends the current link (after unpairing): the laptop can't come back without pairing again. */
    fun dropLink() {
        val l = link ?: return
        thread(name = "drop-link") { try { l.close() } catch (e: Exception) {} }
    }

    /** Ends everything this phone streams to a laptop: its screen, mic, sound, camera and second screen. */
    private fun stopStreams() {
        try { MirrorService.stopFromLaptop() } catch (e: Exception) {}
        try { MicService.stopFromLaptop() } catch (e: Exception) {}
        try { AudioShareService.stopFromLaptop() } catch (e: Exception) {}
        try { CameraActivity.stopFromLaptop(null) } catch (e: Exception) {}
        try { ScreenActivity.stopFromLaptop(null) } catch (e: Exception) {}
        main.post { LaptopSpeaker.off(this, tell = false) }
        CallWire.end("lost")
    }

    override fun onDestroy() {
        running = false
        stopStreams()
        CallWire.leave()
        ClipShare.stopListening(this)
        MediaWatch.stop()
        LaptopMedia.clear(this)
        CallSound.laptopGone(this)
        callNames.over(); watchCallLog()
        Live.laptopGone(this)
        PhotoShare.stop(this)
        ClipAuto.stop()
        try { unregisterReceiver(receiver) } catch (e: Exception) {}
        try { getSystemService(android.net.ConnectivityManager::class.java).unregisterNetworkCallback(netWatch) } catch (e: Exception) {}
        if (Build.VERSION.SDK_INT >= 27) try {
            (wallpaperListener as? android.app.WallpaperManager.OnColorsChangedListener)
                ?.let { android.app.WallpaperManager.getInstance(this).removeOnColorsChangedListener(it) }
        } catch (e: Exception) {}
        try { btServer?.close() } catch (e: Exception) {}
        try { tcpServer?.close() } catch (e: Exception) {}
        try { link?.close?.invoke() } catch (e: Exception) {}
        io.shutdownNow()
        linkKind = ""
        instance = null
        status = "stopped"
        PcState.gone()
        NyxWidget.refresh(this)
        super.onDestroy()
    }

    // ------------------------------------------------------------------ link

    /** The first [n] of a list from the laptop: these are kept, and read often. */
    private fun few(a: JSONArray?, n: Int) = JSONArray().also { for (i in 0 until minOf(a?.length() ?: 0, n)) it.put(a!!.opt(i)) }

    private fun acceptLoop() {
        while (running) {
            try {
                val adapter = (getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter
                if (adapter == null || !adapter.isEnabled) {
                    status = "Bluetooth is off"
                    Thread.sleep(3000)
                    continue
                }
                if (link == null) status = "waiting for laptop"
                // Bluetooth isn't allowed: the link still works over Wi-Fi and the cable
                if (Build.VERSION.SDK_INT >= 31 && checkSelfPermission(android.Manifest.permission.BLUETOOTH_CONNECT) != android.content.pm.PackageManager.PERMISSION_GRANTED) {
                    Thread.sleep(5000)
                    continue
                }
                val srv = adapter.listenUsingRfcommWithServiceRecord("Nyx", APP_UUID)
                btServer = srv
                val s = srv.accept()
                try { srv.close() } catch (e: Exception) {}
                btServer = null
                val addr = try { s.remoteDevice.address ?: "" } catch (e: Exception) { "" }
                val name = try { s.remoteDevice.name ?: "a laptop" } catch (e: Exception) { "a laptop" }
                val l = Link(s.inputStream, s.outputStream, { try { s.close() } catch (e: Exception) {} },
                    null, "Bluetooth", peer = addr, peerName = name)
                thread(name = "bt-link") {
                    // Any device already paired with this phone (a car, a friend's laptop) could
                    // open this channel. Nothing is shared until you allow it here once.
                    if (Pairing.isApprovedBt(this, addr) || (!recentlyDenied(addr) && awaitApproval(l))) {
                        runLink(l, LineIn(BufferedInputStream(s.inputStream)))
                    } else {
                        try { l.close() } catch (e: Exception) {}
                    }
                }
            } catch (e: Exception) {
                try { btServer?.close() } catch (x: Exception) {}
                btServer = null
                if (running) {
                    status = "error: " + (e.message ?: e.javaClass.simpleName)
                    try { Thread.sleep(2000) } catch (ie: InterruptedException) {}
                }
            }
        }
    }

    // ------------------------------------------------------------ approval

    /** A laptop asking to link. [code] is set for Wi-Fi pairing: it must match the laptop's. */
    class Pending(val address: String, val name: String, val code: String = "") {
        /** Ties the notification's Allow / Deny to this exact question, not just to whoever asked. */
        val id: Long = java.security.SecureRandom().nextLong()
        val done = java.util.concurrent.CountDownLatch(1)
        @Volatile var allowed = false
    }

    /** The laptop waiting to be allowed, if any. The main screen shows it with Allow / Deny. */
    @Volatile var pending: Pending? = null
        private set

    private val askLock = Any()

    private fun awaitApproval(l: Link): Boolean {
        if (l.peer.isEmpty()) return false
        return ask(Pending(l.peer, l.peerName), 90)
    }

    /** Show the question (notification + main screen) and wait for Allow / Deny. */
    private fun ask(p: Pending, seconds: Long): Boolean {
        // one question at a time: another laptop can't push this one away (or get it refused).
        // The same laptop asking again to link over Bluetooth replaces its own older question.
        synchronized(askLock) {
            val old = pending
            if (old != null && old.address != p.address) return false
            // a pairing code on screen is never swapped for another one: the laptop's id travels in
            // the clear, so "the same laptop asking again" could be someone else on the Wi-Fi
            if (old != null && (old.code.isNotEmpty() || p.code.isNotEmpty())) return false
            pending = p
            old?.done?.countDown()
        }
        status = "waiting for you to allow " + p.name
        showApprovalNotification(p)
        emit(JSONObject().put("t", "approval"))
        val answered = p.done.await(seconds, java.util.concurrent.TimeUnit.SECONDS)
        synchronized(askLock) {
            if (pending !== p) return false // replaced: the newer question is on screen now
            pending = null
        }
        getSystemService(NotificationManager::class.java).cancel(APPROVAL_ID)
        emit(JSONObject().put("t", "approval"))
        return answered && p.allowed
    }

    /**
     * Pairing over Wi-Fi, no Bluetooth needed. Both sides make a fresh P-256 key pair; the
     * laptop commits to its key (a hash) before seeing ours, then reveals it, so nobody in
     * the middle can try keys until the 6-digit codes happen to match. Both screens show the
     * code; the pairing is saved only when you allow it here AND confirm it on the laptop.
     */
    private fun wifiPair(s: Socket, input: LineIn, out: java.io.OutputStream, first: JSONObject, deadline: Runnable) {
        fun line(o: JSONObject) { out.write((o.toString() + "\n").toByteArray(Charsets.UTF_8)); out.flush() }
        val laptopId = first.getString("laptop").take(64)
        val laptopName = first.optString("name", "a laptop").take(64)
        val commit = LinkCipher.unb64(first.getString("commit"))
        // only when you pressed Pair (or have Nyx open with nothing paired): no one can make it ask
        if (!Announce.mayPair(Pairing.count(this))) { line(JSONObject().put("t", "nyx_pair_no").put("why", "closed")); return }
        if (commit.size != 32) return
        if (recentlyDenied("wifi:$laptopId")) { line(JSONObject().put("t", "nyx_pair_no").put("why", "denied")); return }
        if (pending != null) { line(JSONObject().put("t", "nyx_pair_no").put("why", "busy")); return }

        val keys = PairCrypto.newKeyPair()
        val pubPhone = PairCrypto.publicBytes(keys)
        line(JSONObject().put("t", "nyx_pair_pub").put("phone", Pairing.phoneId(this))
            .put("name", deviceName(this)).put("pub", LinkCipher.b64(pubPhone)))

        val reveal = JSONObject(input.readLine() ?: return)
        val pubLaptop = LinkCipher.unb64(reveal.getString("pub"))
        if (reveal.optString("t") != "nyx_pair_reveal" || !LinkCipher.same(PairCrypto.sha256(pubLaptop), commit)) return
        val z = PairCrypto.agree(keys, pubLaptop)
        val secret = PairCrypto.secret(z, pubPhone, pubLaptop)
        val code = PairCrypto.code(z, pubPhone, pubLaptop)

        main.removeCallbacks(deadline)
        main.postDelayed(deadline, 300_000)
        s.soTimeout = 130_000 // the person needs time to compare the codes
        // the laptop's answer can come before or after yours. Read it as it comes, so a laptop that
        // cancels or goes away takes its code off this screen at once (instead of blocking a retry)
        val q = Pending("wifi:$laptopId", laptopName, code)
        val next = java.util.concurrent.CompletableFuture<String?>()
        thread(name = "pair-answer") {
            val got = try { input.readLine() } catch (e: Exception) { null }
            next.complete(got)
            val no = got == null || try { JSONObject(got).optString("t") != "nyx_pair_ok" } catch (e: Throwable) { true }
            if (no && q.done.count > 0) { q.allowed = false; q.done.countDown() }
        }
        val allowed = ask(q, 120)
        if (!allowed) { line(JSONObject().put("t", "nyx_pair_no")); return }
        line(JSONObject().put("t", "nyx_pair_ok"))
        val got = try { next.get(130, java.util.concurrent.TimeUnit.SECONDS) } catch (e: Exception) { null }
        val answer = JSONObject(got ?: return)
        if (answer.optString("t") != "nyx_pair_ok") return
        Pairing.pair(this, laptopId, laptopName, LinkCipher.b64(secret))
        Announce.closePairing()
        emit(JSONObject().put("t", "link").put("kind", ""))
    }

    /** Devices you said no to are not allowed to ask again for 10 minutes (no prompt spam). */
    private val deniedUntil = java.util.concurrent.ConcurrentHashMap<String, Long>()

    /** You pressed Pair yourself: a Deny from before (a slip, or the wrong moment) no longer counts. */
    fun forgiveDenied() = deniedUntil.clear()

    fun recentlyDenied(address: String) = (deniedUntil[address] ?: 0L) > System.currentTimeMillis()

    /** Called from the notification buttons and the main screen. */
    fun resolve(address: String, allow: Boolean, id: Long? = null) {
        val p = pending ?: return
        if (p.address != address) return
        if (id != null && p.id != id) return // a button left over from an earlier question
        if (allow && !address.startsWith("wifi:")) Pairing.approveBt(this, address)
        if (!allow) deniedUntil[address] = System.currentTimeMillis() + 10 * 60 * 1000
        p.allowed = allow
        p.done.countDown()
    }

    private fun showApprovalNotification(p: Pending) {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(APPROVE_CHANNEL, "Laptop requests", NotificationManager.IMPORTANCE_HIGH))
        fun action(allow: Boolean): android.app.PendingIntent {
            val i = Intent(this, ApprovalReceiver::class.java)
                .putExtra(ApprovalReceiver.EXTRA_ADDRESS, p.address)
                .putExtra(ApprovalReceiver.EXTRA_ALLOW, allow)
                .putExtra(ApprovalReceiver.EXTRA_ID, p.id)
            return android.app.PendingIntent.getBroadcast(this, if (allow) 1 else 2, i,
                android.app.PendingIntent.FLAG_IMMUTABLE or android.app.PendingIntent.FLAG_UPDATE_CURRENT)
        }
        val open = android.app.PendingIntent.getActivity(this, 3, Intent(this, MainActivity::class.java),
            android.app.PendingIntent.FLAG_IMMUTABLE)
        val n = Notification.Builder(this, APPROVE_CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_nyx)
            .setContentTitle(if (p.code.isNotEmpty()) "Pair with ${p.name}? Code ${p.code.take(3)} ${p.code.drop(3)}"
                             else "Allow ${p.name} to link with Nyx?")
            .setContentText(if (p.code.isNotEmpty()) "Allow only if the laptop shows the same code."
                            else "It will see your notifications, texts and contacts, and can make calls.")
            .setContentIntent(open)
            .addAction(Notification.Action.Builder(null, "Allow", action(true)).build())
            .addAction(Notification.Action.Builder(null, "Deny", action(false)).build())
            .setAutoCancel(true)
            .build()
        try { nm.notify(APPROVAL_ID, n) } catch (e: Exception) {}
    }

    /**
     * The Wi-Fi door: the laptop connects here after hearing our beacon. It only opens on
     * the Wi-Fi address (never on mobile data), and moves when the Wi-Fi address changes.
     */
    private fun wifiAcceptLoop() {
        while (running) {
            val ip = wifiIp()
            if (ip.isEmpty()) {
                try { Thread.sleep(3000) } catch (ie: InterruptedException) {}
                continue
            }
            try {
                val srv = ServerSocket()
                srv.reuseAddress = true
                srv.bind(InetSocketAddress(InetAddress.getByName(ip), TCP_PORT))
                srv.soTimeout = 5000
                tcpServer = srv
                while (running && wifiIp() == ip) {
                    val s = try { srv.accept() } catch (t: java.net.SocketTimeoutException) { continue }
                    // a flood of half-open connections must not pile up threads
                    // (and one device can only have two of them, so it can't keep everyone else out)
                    val from = s.inetAddress?.hostAddress ?: ""
                    val many = perPeer.merge(from, 1, Int::plus)!! > 2
                    if (handshakes.incrementAndGet() > 8 || many) {
                        peerDone(from)
                        handshakes.decrementAndGet()
                        try { s.close() } catch (e: Exception) {}
                        continue
                    }
                    thread(name = "wifi-link") { wifiHandshake(s, from = from) }
                }
                try { srv.close() } catch (e: Exception) {}
            } catch (e: Exception) {
                try { tcpServer?.close() } catch (e2: Exception) {}
                if (running) try { Thread.sleep(3000) } catch (ie: InterruptedException) {}
            }
        }
    }

    /**
     * The USB door: the laptop reaches it through the cable (adb's port forwarding), on the
     * phone's internal address only, so nothing on Wi-Fi or mobile data can see it. Same
     * pairing proof and encryption as Wi-Fi.
     */
    private fun usbAcceptLoop() {
        while (running) {
            try {
                val srv = ServerSocket()
                srv.reuseAddress = true
                srv.bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), TCP_PORT))
                srv.soTimeout = 5000
                while (running) {
                    val s = try { srv.accept() } catch (t: java.net.SocketTimeoutException) { continue }
                    if (handshakes.incrementAndGet() > 4) {
                        handshakes.decrementAndGet()
                        try { s.close() } catch (e: Exception) {}
                        continue
                    }
                    thread(name = "usb-link") { wifiHandshake(s, "USB") }
                }
                try { srv.close() } catch (e: Exception) {}
            } catch (e: Exception) {
                if (running) try { Thread.sleep(3000) } catch (ie: InterruptedException) {}
            }
        }
    }

    private val perPeer = java.util.concurrent.ConcurrentHashMap<String, Int>()
    private fun peerDone(from: String) { if (from.isNotEmpty()) perPeer.computeIfPresent(from) { _, n -> if (n <= 1) null else n - 1 } }
    private val handshakes = java.util.concurrent.atomic.AtomicInteger(0)

    /**
     * Mutual proof of the pairing secret (see LinkCipher), then an encrypted link.
     * Anything that fails the handshake is dropped without hearing a single message.
     */
    private fun wifiHandshake(s: Socket, kind: String = "Wi-Fi", from: String = "") {
        var counted = true
        // the whole handshake has this long: sending one byte at a time can't hold the door open
        val deadline = Runnable { try { s.close() } catch (e: Exception) {} }
        main.postDelayed(deadline, 15_000)
        try {
            s.tcpNoDelay = true
            s.sendBufferSize = 128 * 1024 // a file being sent never puts much between the mousepad and the laptop
            s.soTimeout = 8000
            val raw = BufferedInputStream(s.getInputStream())
            val input = LineIn(raw)
            input.maxLen = 16 * 1024 // nothing unverified gets to use much memory
            val out = s.getOutputStream()
            val nPhone = LinkCipher.random(16)
            out.write((JSONObject().put("t", "nyx_hello").put("phone", Pairing.phoneId(this))
                .put("n", LinkCipher.b64(nPhone)).toString() + "\n").toByteArray(Charsets.UTF_8))
            out.flush()

            val auth = JSONObject(input.readLine() ?: throw java.io.IOException("closed"))
            if (auth.optString("t") == "nyx_pair") { wifiPair(s, input, out, auth, deadline); return }
            if (auth.optString("t") == "nyx_helper" && kind == "USB") { // not the laptop: Nyx's own helper, on this phone
                CallWire.serve(this, s, raw, auth, nPhone) { main.removeCallbacks(deadline); handshakes.decrementAndGet(); counted = false }
                return
            }
            val laptopId = auth.getString("laptop")
            val entry = Pairing.laptop(this, laptopId) ?: run {
                // say why, so that laptop can tell its user to pair again (instead of a bare hang-up)
                try { out.write((JSONObject().put("t", "nyx_auth_no").put("why", "unpaired").toString() + "\n").toByteArray(Charsets.UTF_8)); out.flush() } catch (e: Exception) {}
                throw SecurityException("unknown laptop")
            }
            val secret = LinkCipher.unb64(SecretBox.open(entry.getString("secret")) ?: throw SecurityException("the Keystore lost it"))
            val nLaptop = LinkCipher.unb64(auth.getString("n"))
            if (nLaptop.size != 16) throw SecurityException("bad hello")
            if (auth.optString("t") != "nyx_auth" ||
                !LinkCipher.same(LinkCipher.unb64(auth.getString("mac")), LinkCipher.mac(secret, "L", nPhone, nLaptop))
            ) throw SecurityException("laptop failed the pairing check")

            out.write((JSONObject().put("t", "nyx_auth_ok")
                .put("mac", LinkCipher.b64(LinkCipher.mac(secret, "P", nLaptop, nPhone))).toString() + "\n")
                .toByteArray(Charsets.UTF_8))
            out.flush()
            // the laptop pings every 30 s; this long without a word means it went to sleep or
            // dropped off Wi-Fi without closing the socket. End the link, so the phone shows
            // the truth and Wake sends its signal.
            s.soTimeout = 75_000

            val cipher = LinkCipher(LinkCipher.mac(secret, "K", nPhone, nLaptop))
            val l = Link(s.getInputStream(), out, { try { s.close() } catch (e: Exception) {} }, cipher, kind, laptopId)
            main.removeCallbacks(deadline)
            handshakes.decrementAndGet() // verified: no longer counts against the handshake limit
            peerDone(from)
            counted = false
            input.maxLen = 4 * 1024 * 1024
            runLink(l, input)
        } catch (e: Throwable) {
            // Throwable, not Exception: a stranger's deeply nested JSON overflows the parser's stack,
            // and a StackOverflowError left uncaught here would take the whole app down
            try { s.close() } catch (e2: Exception) {}
        } finally {
            main.removeCallbacks(deadline)
            try { s.close() } catch (e: Exception) {}
            if (counted) { handshakes.decrementAndGet(); peerDone(from) }
        }
    }

    /**
     * While on Wi-Fi and paired, tell the laptop we're here: every two seconds while it matters,
     * every ten with the screen off (see Announce). Also while
     * linked over Bluetooth, so the laptop can move over to the faster Wi-Fi link.
     */
    private fun beaconLoop() {
        var sock: DatagramSocket? = null
        while (running) {
            try {
                // a laptop that went quiet while the phone slept: end the link now, so the phone
                // shows the truth and announces itself again
                link?.let {
                    if (Link.stale(it.heardAt, android.os.SystemClock.elapsedRealtime())) {
                        android.util.Log.w("Nyx", "link: nothing from the laptop for " + (android.os.SystemClock.elapsedRealtime() - it.heardAt) / 1000 + " s, ended")
                        it.close()
                    }
                }
                val current = link
                // announced even before pairing, so the laptop can offer "Pair" without Bluetooth
                if ((current == null || current.kind == "Bluetooth") && wifiIp().isNotEmpty() && beaconDue()) {
                    if (sock == null) sock = DatagramSocket().also { it.broadcast = true }
                    val data = JSONObject().put("nyx", 1).put("phone", Pairing.phoneId(this)).put("port", TCP_PORT)
                        // the phone's name only while someone could be pairing
                        .put("name", if (Announce.mayPair(Pairing.count(this))) deviceName(this).take(48) else "")
                        .toString().toByteArray(Charsets.UTF_8)
                    for (target in broadcastTargets()) {
                        try { sock.send(DatagramPacket(data, data.size, target, BEACON_PORT)) } catch (e: Exception) {}
                    }
                }
                // keep the laptop's phone card current (only sends when something changed)
                if (link != null) sendStatus(force = false)
            } catch (e: Exception) {
                try { sock?.close() } catch (e2: Exception) {}
                sock = null
            }
            try { Thread.sleep(2000) } catch (ie: InterruptedException) {}
        }
        try { sock?.close() } catch (e: Exception) {}
    }

    private var lastBeacon = 0L

    /** The loop wakes every two seconds anyway; announcing is the part that costs. */
    private fun beaconDue(): Boolean {
        val screenOn = try { getSystemService(android.os.PowerManager::class.java).isInteractive } catch (e: Exception) { true }
        val now = android.os.SystemClock.elapsedRealtime()
        if (now - lastBeacon < Announce.pause(screenOn) - 500) return false
        lastBeacon = now
        return true
    }

    private fun broadcastTargets(): List<InetAddress> {
        val out = mutableListOf<InetAddress>(InetAddress.getByName("255.255.255.255"))
        try {
            for (ni in NetworkInterface.getNetworkInterfaces() ?: return out) {
                if (!ni.isUp || ni.isLoopback) continue
                for (ia in ni.interfaceAddresses) ia.broadcast?.let { out.add(it) }
            }
        } catch (e: Exception) {
        }
        return out.distinct()
    }

    private val linkLock = Any()

    /** Make this the one live link (dropping any older one), then serve it until it closes. */
    private fun runLink(l: Link, input: LineIn) {
        var why = "replaced"
        synchronized(linkLock) {
            if (!running) { try { l.close() } catch (e: Exception) {}; return }
            // counted from now, not from the handshake: a slow Allow mustn't make a new link look stale
            l.heardAt = android.os.SystemClock.elapsedRealtime()
            val old = link
            link = l
            linkKind = l.kind
            linkLaptop = l.laptopId
            if (old != null && old !== l) {
                try { old.close() } catch (e: Exception) {}
                FileShare.abortAll(this) // its half-received files can't be finished here
            }
        }
        status = "connected over " + l.kind
        NyxWidget.refresh(this)
        if (l.laptopId.isNotEmpty()) {
            Pairing.setCurrent(this, l.laptopId)
            Pairing.update(this, l.laptopId, JSONObject().put("linked_since", System.currentTimeMillis()))
        }
        try {
            send(
                JSONObject().put("t", "hello")
                    .put("phone", Pairing.phoneId(this))
                    .put("paired", Pairing.ids(this))
                    .put("device", deviceName(this))
                    .put("android", Build.VERSION.RELEASE)
                    .put("ip", wifiIp())
                    .put("proto", 3)
                    .put("screen", true) // can be a second screen
                    .put("listen", true) // can be the laptop's speaker
                    .put("camera", true) // can be a webcam
                    .put("mic", true)    // can be a microphone
                    .put("mirror", true) // can show its screen over Wi-Fi
                    .put("audio", Build.VERSION.SDK_INT >= 29) // can play its sound on the laptop
                    .put("clip", true)   // shares the clipboard
                    .put("app", try { packageManager.getPackageInfo(packageName, 0).versionName } catch (e: Exception) { "" })
                    .put("notifAccess", NotifListener.hasAccess(this))
                    .put("wallAccess", Wallpaper.canReadWallpaper())
                    .put("controlAuto", ControlSwitch.canToggle(this)) // payment-app fix already done
            )
            NotifListener.rebindIfNeeded(this)
            sendStatus(force = true)
            sendWallpaper()
            main.post { if (link === l) sendCallNow() }
            // only now tell the screen: anything it asks for goes out after the hello
            emit(JSONObject().put("t", "link").put("kind", l.kind))
            PcState.linked()
            why = "the laptop closed it"
            while (running && link === l) {
                val raw = input.readLine() ?: break
                l.heardAt = android.os.SystemClock.elapsedRealtime()
                if (raw.isBlank()) continue
                // a Wi-Fi line that fails to decrypt is tampering or a broken link: end it
                val line = l.cipher?.open(raw) ?: raw
                try {
                    handleCommand(JSONObject(line), l)
                } catch (e: Throwable) { // (a broken message can also run Android out of stack or memory)
                    send(JSONObject().put("t", "error").put("msg", e.message ?: e.javaClass.simpleName))
                }
            }
        } catch (e: Exception) {
            why = e.javaClass.simpleName
        } finally {
            try { l.close() } catch (e: Exception) {}
            val mine = synchronized(linkLock) {
                // the timer goes with this link while it's still this one: a newer link may already have its own
                (link === l).also { if (it) { link = null; linkKind = ""; Live.laptopGone(this) } }
            }
            // (in a moment: if another link took this one's place, the answer for a file may still come over that)
            main.postDelayed({ outbox.linkEnded(l) }, 3_000)
            if (mine) {
                LaptopSpeaker.linkGone(this)
                android.util.Log.i("Nyx", "link: " + l.kind + " link ended, " + why)
                FileShare.abortAll(this) // half-received files from this link are thrown away
                // the screen, mic and sound shared with that laptop stop too, unless it's back within a
                // few seconds (a Wi-Fi blip): otherwise the phone keeps recording and stays awake for nobody
                main.postDelayed({ if (link == null) stopStreams() }, 15_000)
                PcState.gone()
                Announce.hurry()
                NyxWidget.refresh(this)
                LaptopMedia.clear(this) // its controls would have nothing to control
                CallSound.laptopGone(this)
                status = "waiting for laptop"
                if (linkLaptop.isNotEmpty())
                    Pairing.update(this, linkLaptop, JSONObject().put("last_seen", System.currentTimeMillis()))
                emit(JSONObject().put("t", "link").put("kind", ""))
            }
        }
    }

    /** An answer counts whether or not the main screen is there to show it. */
    private fun emit(o: JSONObject) {
        main.post { try { Requests.heard(o); onLaptopEvent?.invoke(o) } catch (e: Exception) {} }
    }

    /**
     * Writes one message and waits until it's on the wire, so a big file is sent at the
     * link's pace instead of piling up in memory. Returns false when there's no link.
     */
    fun sendNow(o: JSONObject, only: Link? = null): Boolean {
        val text = o.toString()
        return try {
            io.submit<Boolean> {
                padNow()
                val l = link ?: return@submit false
                // a file's pieces go only over the link it started on: a newer link never saw its start
                if (only != null && l !== only) return@submit false
                try {
                    val line = l.cipher?.seal(text) ?: text
                    l.output.write((line + "\n").toByteArray(Charsets.UTF_8))
                    l.output.flush()
                    true
                } catch (e: Exception) {
                    try { l.close() } catch (e2: Exception) {}
                    false
                }
            }.get()
        } catch (e: Exception) { false }
    }

    // told from here and not from a screen: the main one may be closed by the time a big file is over
    private val outbox = Outbox<Link>({ link }, { o, l -> sendNow(o, l) }) { f, ok, msg ->
        FileShare.sentResult(this, f.name, ok, msg)
        emit(JSONObject().put("t", "file_done").put("id", f.id).put("ok", ok).put("msg", msg))
    }

    /** Sends files to the linked laptop, one after another, on a background thread. */
    fun sendFiles(files: List<FileShare.Outgoing>) {
        thread(name = "nyx-send-files") {
            outbox.send(this, files, Pairing.current(this)?.second?.optString("name")?.ifEmpty { null } ?: "your laptop")
        }
    }

    private val padOut = PadOut()

    /** From the mousepad: goes ahead of anything else waiting (a file's pieces), in its own order. */
    fun sendPad(o: JSONObject) {
        if (!padOut.add(o)) return
        try { io.execute { padNow() } } catch (e: Exception) {}
    }

    /** On the io thread only. */
    private fun padNow() {
        val all = padOut.take()
        val l = link ?: return
        if (all.isEmpty()) return
        try {
            for (o in all) {
                val text = o.toString()
                l.output.write(((l.cipher?.seal(text) ?: text) + "\n").toByteArray(Charsets.UTF_8))
            }
            l.output.flush()
        } catch (e: Exception) {
            // close only the link this write failed on, never a newer one
            try { l.close() } catch (e2: Exception) {}
        }
    }

    /** Queue one JSON message for the laptop. Safe to call from any thread. */
    fun send(o: JSONObject) {
        val text = o.toString()
        try {
            io.execute {
                padNow()
                val l = link ?: return@execute
                try {
                    val line = l.cipher?.seal(text) ?: text
                    l.output.write((line + "\n").toByteArray(Charsets.UTF_8))
                    l.output.flush()
                } catch (e: Exception) {
                    // close only the link this write failed on, never a newer one
                    try { l.close() } catch (e2: Exception) {}
                }
            }
        } catch (e: Exception) {
        }
    }

    // ---------------------------------------------------------- laptop control

    /** lock, sleep, restart, shutdown or cancel. Returns false when no laptop is linked. */
    fun laptopCommand(action: String): Boolean {
        if (link == null) return false
        send(JSONObject().put("t", "pc").put("action", action))
        return true
    }

    // ------------------------------------------------------------ phone card

    @Volatile private var lastStatus = ""

    /** Battery, charging, signal bars, Wi-Fi and Bluetooth, for the laptop's phone card. */
    private fun sendStatus(force: Boolean) {
        val o = JSONObject().put("t", "status")
        try {
            val bi = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
            val level = bi?.getIntExtra(android.os.BatteryManager.EXTRA_LEVEL, -1) ?: -1
            val scale = bi?.getIntExtra(android.os.BatteryManager.EXTRA_SCALE, 100) ?: 100
            if (level >= 0 && scale > 0) o.put("battery", level * 100 / scale)
            o.put("charging", (bi?.getIntExtra(android.os.BatteryManager.EXTRA_PLUGGED, 0) ?: 0) != 0)
            o.put("saver", getSystemService(android.os.PowerManager::class.java)?.isPowerSaveMode == true)
        } catch (e: Exception) {
        }
        try {
            if (Build.VERSION.SDK_INT >= 28) {
                val ss = getSystemService(TelephonyManager::class.java)?.signalStrength
                if (ss != null) o.put("signal", ss.level) // 0..4
            }
        } catch (e: Exception) {
        }
        o.put("wifi", wifiIp().isNotEmpty())
        o.put("bt", try { (getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter?.isEnabled == true } catch (e: Exception) { false })
        val text = o.toString()
        if (!force && text == lastStatus) return
        lastStatus = text
        send(o)
    }

    /**
     * The picture for the laptop's phone card. Android doesn't let apps read the wallpaper
     * itself, so this is the picture chosen in Nyx (small JPEG) plus the wallpaper's main
     * colour, which any app may read.
     */
    fun sendWallpaper() {
        Thread {
            try {
                val bmp = Wallpaper.picture(this)
                val o = JSONObject().put("t", "wallpaper")
                if (bmp != null) o.put("jpg", Wallpaper.toJpegBase64(bmp)) else o.put("why", Wallpaper.lastWhy.take(160))
                Wallpaper.mainColor(this)?.let { o.put("color", it) }
                send(o)
            } catch (e: Exception) {
            }
        }.start()
    }

    fun requestPowerLog(): Boolean {
        if (link == null) return false
        send(JSONObject().put("t", "get_power_log"))
        return true
    }

    // -------------------------------------------------------------- commands

    @Suppress("DEPRECATION") // acceptRingingCall/endCall are the only call controls a non-dialer app gets
    private fun handleCommand(c: JSONObject, l: Link) {
        when (c.optString("t")) {
            // a pairing secret is only ever accepted over Bluetooth, never over Wi-Fi
            "pair" -> if (l.kind == "Bluetooth") {
                val id = c.getString("laptop")
                Pairing.pair(this, id, c.optString("name", "Laptop"), c.getString("secret"))
                linkLaptop = id
                send(JSONObject().put("t", "paired").put("laptop", id))
                emit(JSONObject().put("t", "link").put("kind", l.kind))
            }
            "laptop_info" -> {
                val id = c.optString("laptop")
                if (id.isNotEmpty() && Pairing.laptop(this, id) != null) {
                    linkLaptop = id
                    Pairing.setCurrent(this, id)
                    Pairing.update(this, id, JSONObject()
                        .put("name", c.optString("name", "Laptop"))
                        .put("macs", few(c.optJSONArray("macs"), 8))
                        .put("bcast", few(c.optJSONArray("bcast"), 16))
                        .put("control", c.optBoolean("control", true))
                        .put("linked_since", System.currentTimeMillis()))
                    emit(JSONObject().put("t", "link").put("kind", l.kind))
                }
                ClipShare.laptopWants = c.optBoolean("clip", true)
            }
            // shared clipboard: the laptop copied text, or switched the feature on or off
            "clip" -> ClipShare.fromLaptop(this, c.optString("text"))
            "clip_on" -> ClipShare.laptopWants = c.optBoolean("on", true)
            // a web link shared on the laptop opens here
            "open_url" -> OpenLink.fromLaptop(this, c.optString("url"))
            // music: what's playing, and play/pause/skip from the laptop
            "media_cmd" -> MediaWatch.command(c.optString("cmd"), c.optLong("pos", -1))
            "pc_timer" -> Live.timer(this, c) // the laptop's timer, as a live update
            "pc_media" -> LaptopMedia.update(this, c) // what plays on the laptop, for the card and Android's media controls
            "shot_new" -> ShotPop.onMessage(this, c)
            "shots", "shot", "shot_trash_done" -> ShotsActivity.onMessage(c) // the laptop's screenshots, while that screen is open
            "pc_state", "pc_find", "focus" -> PcState.onMessage(c)
            "lyrics" -> PlayerActivity.onMessage(c)
            "pc_files", "pc_file_no" -> FilesActivity.onMessage(c)
            "remote_off" -> { PcState.onMessage(c); Live.refused(this); TouchpadActivity.refused(); ControllerActivity.refused(); ScreenActivity.refused() }
            "pad_state", "pad_rumble" -> ControllerActivity.onMessage(c)
            "get_media" -> MediaWatch.wanted(c.optBoolean("on", true))
            "call_sound_ask" -> CallSound.ask(this, l.laptopId, c.optBoolean("on"), c.optString("mac"), c.optString("name"), c.optBoolean("wire"))
            // a call's sound over this link: two fresh keys, one for each direction
            "call_wire" -> {
                val key = LinkCipher.unb64(c.getString("key"))
                val mic = LinkCipher.unb64(c.getString("mic"))
                if (key.size == 32 && mic.size == 32) CallWire.begin(this, c.optInt("id"), key, mic, c.optInt("way"), c.optBoolean("sure"))
            }
            "call_wire_way" -> CallWire.way(c.optInt("id"), c.optInt("way"))
            "call_wire_mute" -> CallWire.mute(c.optInt("id"), c.optBoolean("off"))
            "call_wire_stop" -> CallWire.end("laptop", c.optInt("id"))
            // recent photos and screenshots
            "get_photos" -> PhotoShare.sendList(this)
            "get_albums" -> PhotoShare.sendAlbums(this)
            "get_album" -> PhotoShare.sendAlbum(this, c.optString("id"), c.optInt("from"), c.optString("req"))
            "photo_get" -> PhotoShare.sendFull(this, c.optString("id"), c.optString("req"))
            "photo_trash" -> PhotoTrash.ask(this, c.optJSONArray("ids"), c.optString("req")) // the phone always asks you first
            "get_status" -> { sendStatus(force = true); sendWallpaper() }
            "file_start", "file_part", "file_end", "file_cancel" -> FileShare.onMessage(this, c)?.let {
                send(it)
                if (!it.optBoolean("ok")) FilesActivity.onMessage(JSONObject().put("t", "pc_file_no").put("msg", it.optString("msg"))) // "Getting..." there is over
            }
            "file_done" -> {
                if (PhotoShare.isFetch(c.optString("id"))) return // a picture the laptop asked for: no "Sent" notice
                outbox.ended(c.optString("id"), c.optBoolean("ok"), c.optString("msg"))
            }
            "get_wa" -> if (WhatsApp.ENABLED) WhatsApp.all().forEach { send(it) }
            "ring" -> FindPhone.start(this) { send(JSONObject().put("t", "ring_done")) }
            "ring_stop" -> FindPhone.stop(this)
            // second screen: a fresh key for one session, only ever sent inside this link
            "screen_offer" -> {
                val key = LinkCipher.unb64(c.getString("key"))
                if (key.size == 32) ScreenActivity.offer(this, key, if (c.has("sound")) c.optBoolean("sound") else null,
                    video = c.optString("video") == "h264", w = c.optInt("w"), h = c.optInt("h"))
            }
            // the laptop's sound on this phone: on, off, and what plays where
            "screen_sound", "screen_sound_state", "listen" -> LaptopSpeaker.onLaptop(this, c)
            "screen_stop" -> ScreenActivity.stopFromLaptop(null)
            // webcam: a fresh key for one session, only ever sent inside this link
            "cam_offer" -> {
                val key = LinkCipher.unb64(c.getString("key"))
                if (key.size == 32) CameraActivity.offer(this, key)
            }
            "cam_stop" -> CameraActivity.stopFromLaptop(null)
            // microphone: same idea, its own fresh key
            "mic_offer" -> {
                val key = LinkCipher.unb64(c.getString("key"))
                if (key.size == 32) MicService.offer(this, key)
            }
            "mic_stop" -> MicService.stopFromLaptop()
            "mic_error" -> {
                MicService.stopFromLaptop()
                // the laptop said why (VB-Cable missing, say): show it here too, not just "Mic off"
                c.optString("msg").take(300).takeIf { it.isNotBlank() }?.let { msg ->
                    main.post { android.widget.Toast.makeText(this, msg, android.widget.Toast.LENGTH_LONG).show() }
                }
            }
            // screen mirroring over Wi-Fi
            "mirror_offer" -> {
                val key = LinkCipher.unb64(c.getString("key"))
                // "with sound": a second key for the phone's audio, on the same sharing session
                MirrorService.pendingAudioKey = c.optString("audioKey").takeIf { it.isNotEmpty() }
                    ?.let { LinkCipher.unb64(it) }?.takeIf { it.size == 32 }
                MirrorService.pendingVideo = c.optBoolean("h264", false)
                MirrorService.pendingSize = c.optInt("size", 1600)
                MirrorService.pendingFps = c.optInt("fps", 60)
                if (key.size == 32) MirrorService.offer(this, key)
            }
            "mirror_stop" -> MirrorService.stopFromLaptop()
            "mirror_input" -> ControlService.instance?.act(c) ?: noControl()
            // the phone's sound on the laptop
            "audio_offer" -> {
                val key = LinkCipher.unb64(c.getString("key"))
                if (key.size == 32) AudioShareService.offer(this, key)
            }
            "audio_stop" -> AudioShareService.stopFromLaptop()
            "audio_error" -> AudioShareService.refusal = c.optString("msg").take(300)
            // which apps' notifications the laptop wants: the list to choose from, and your choice
            "get_notif_apps" -> send(NotifApps.list(this, NotifListener.instance?.activeApps() ?: emptyMap()))
            "notif_mute" -> {
                val arr = c.optJSONArray("pkgs") ?: JSONArray()
                val before = NotifApps.muted(this)
                NotifApps.setMuted(this, (0 until arr.length()).map { arr.optString(it) })
                // switched back on: send what that app has up right now
                if (NotifApps.muted(this) != before) NotifListener.instance?.sendActive(this)
            }
            // the laptop just allowed the on/off switch: turn control off now, unless mirroring
            "control_auto" -> {
                if (!MirrorService.running) ControlSwitch.set(this, false)
                send(JSONObject().put("t", "control_auto_done").put("ok", ControlSwitch.canToggle(this)))
            }
            // the laptop's mute button: muted there = play it on the phone instead
            "audio_here" -> AudioCapture.current?.toLaptop = c.optBoolean("laptop", true)
            "cam_error" -> CameraActivity.stopFromLaptop(c.optString("msg").take(300))
            "screen_windows" -> c.optJSONArray("items")?.let { ScreenActivity.windows(it) }
            "screen_apps" -> c.optJSONArray("items")?.let { ScreenActivity.apps(it) }
            "screen_launched" -> ScreenActivity.launched(c.optBoolean("ok"), c.optString("name"))
            "screen_moved" -> ScreenActivity.moved(c.optBoolean("ok"), c.optBoolean("back"))
            "screen_error" -> ScreenActivity.stopFromLaptop(c.optString("msg").take(300))
            "get_notifs" -> {
                val nl = NotifListener.instance
                if (nl != null) nl.sendActive(this) else NotifListener.rebindIfNeeded(this)
                send(JSONObject().put("t", "notif_access").put("on", NotifListener.hasAccess(this)).put("bound", nl != null))
            }
            "wa_reply" -> if (WhatsApp.ENABLED) {
                val text = c.getString("text").take(4000)
                val problem = WhatsApp.reply(this, c.getString("chat"), text)
                send(JSONObject().put("t", "wa_sent").put("chat", c.getString("chat")).put("ok", problem == null)
                    .put("msg", problem ?: ""))
            }
            "pc_result" -> main.post {
                // from the tile or the widget nothing on screen waits for the answer: a no is said here
                if (!c.optBoolean("ok") && !Requests.waits(c.optString("action")) && c.optString("msg").isNotEmpty())
                    android.widget.Toast.makeText(this, c.optString("msg").take(200), android.widget.Toast.LENGTH_LONG).show()
                emit(c)
            }
            "power_log" -> {
                if (linkLaptop.isNotEmpty())
                    Pairing.update(this, linkLaptop, JSONObject().put("power_log", few(c.optJSONArray("items"), 200)))
                emit(c)
            }
            "ping" -> send(JSONObject().put("t", "pong"))
            // each feature checks its own permission first, and tells the laptop plainly what's
            // missing instead of passing on a raw Android error
            "get_contacts" -> if (need(android.Manifest.permission.READ_CONTACTS, "contacts"))
                send(JSONObject().put("t", "contacts").put("items", readContacts()))
            "get_sms" -> if (need(android.Manifest.permission.READ_SMS, "sms"))
                send(JSONObject().put("t", "sms_list").put("items", readSms(c.optInt("limit", 300).coerceIn(1, 1000))))
            "get_calls" -> if (need(android.Manifest.permission.READ_CALL_LOG, "calls"))
                send(JSONObject().put("t", "calls").put("items", readCalls(c.optInt("limit", 60).coerceIn(1, 200))))
            "send_sms" -> if (need(android.Manifest.permission.SEND_SMS, "send_sms"))
                sendSms(c.getString("to"), c.getString("body"), c.optString("id"))
            "dial" -> if (need(android.Manifest.permission.CALL_PHONE, "calls")) dial(c.getString("number"))
            "answer" -> if (need(android.Manifest.permission.ANSWER_PHONE_CALLS, "calls")) telecom().acceptRingingCall()
            "hangup" -> hangUp(if (c.has("decline")) c.optBoolean("decline") else null)
            "dismiss_notif" -> NotifListener.instance?.dismiss(c.getString("id"))
            "notif_read" -> {
                val id = c.getString("id")
                val ok = NotifListener.instance?.markRead(id) == true
                send(JSONObject().put("t", "notif_read_done").put("id", id).put("ok", ok))
            }
        }
    }

    /**
     * True when the permission is granted. Otherwise tells the laptop which feature is blocked,
     * and whether Android's "restricted settings" lock (sideloaded apps, Android 13+) is the
     * reason, so the laptop can say exactly what to tap.
     */
    private fun need(permission: String, what: String): Boolean {
        if (checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED) return true
        val restricted = Build.VERSION.SDK_INT >= 33 && what in setOf("sms", "send_sms", "calls")
        send(JSONObject().put("t", "error").put("code", "permission").put("what", what).put("restricted", restricted)
            .put("msg", "Nyx on the phone isn't allowed to use " + when (what) {
                "sms", "send_sms" -> "your texts"
                "contacts" -> "your contacts"
                else -> "calls"
            } + " yet."))
        return false
    }

    /** @param decline which button it was (see [HangUp]). */
    @Suppress("DEPRECATION")
    private fun hangUp(decline: Boolean?) {
        val rings = try { getSystemService(TelephonyManager::class.java)?.callState == TelephonyManager.CALL_STATE_RINGING } catch (e: SecurityException) { decline == true }
        val mode = getSystemService(android.media.AudioManager::class.java)?.mode
        val busy = callNames.inCall || mode == android.media.AudioManager.MODE_IN_CALL || mode == android.media.AudioManager.MODE_IN_COMMUNICATION
        when (HangUp.what(decline, rings, busy)) {
            HangUp.What.NOTHING -> {}
            HangUp.What.THE_RINGING_ONE -> if (NotifListener.instance?.declineCall() != true)
                send(JSONObject().put("t", "error").put("msg", "A second caller can only be declined on the phone here. (Android would end the call you're in instead.)"))
            HangUp.What.YOUR_CALL ->
                if (Build.VERSION.SDK_INT < 28) send(JSONObject().put("t", "error").put("msg", "Hang up needs Android 9 or newer"))
                else if (need(android.Manifest.permission.ANSWER_PHONE_CALLS, "calls")) telecom().endCall()
        }
    }

    private fun telecom(): TelecomManager = getSystemService(Context.TELECOM_SERVICE) as TelecomManager

    private fun dial(number: String) {
        telecom().placeCall(Uri.fromParts("tel", number, null), Bundle())
        main.post { if (callNames.dialled(number, System.currentTimeMillis())) { sendCall("offhook"); watchCallLog() } }
    }

    @Suppress("DEPRECATION")
    private fun sendSms(to: String, body: String, id: String) {
        try {
            val sm: SmsManager = if (Build.VERSION.SDK_INT >= 31) {
                getSystemService(SmsManager::class.java)
            } else {
                SmsManager.getDefault()
            }
            val parts = sm.divideMessage(body)
            if (id.isEmpty()) { // an older Nyx on the laptop wants its answer right away
                sm.sendMultipartTextMessage(to, null, parts, null, null)
                send(JSONObject().put("t", "sms_sent").put("ok", true).put("to", to))
            } else sm.sendMultipartTextMessage(to, null, parts, SmsSent.expect(this, id, to, parts.size), null)
        } catch (e: Exception) {
            SmsSent.forget(id)
            send(
                JSONObject().put("t", "sms_sent").put("ok", false).put("to", to).put("id", id)
                    .put("msg", e.message ?: e.javaClass.simpleName)
            )
        }
    }

    // ------------------------------------------------------------------ data

    private fun readContacts(): JSONArray {
        val arr = JSONArray()
        val cols = arrayOf(
            ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME,
            ContactsContract.CommonDataKinds.Phone.NUMBER
        )
        contentResolver.query(
            ContactsContract.CommonDataKinds.Phone.CONTENT_URI, cols, null, null,
            ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME + " ASC"
        )?.use { cur ->
            while (cur.moveToNext()) {
                arr.put(
                    JSONObject()
                        .put("name", cur.getString(0) ?: "")
                        .put("number", cur.getString(1) ?: "")
                )
            }
        }
        return arr
    }

    /** Recent calls, newest first: who, which way (in / out / missed), when, how long. */
    private fun readCalls(limit: Int): JSONArray {
        val arr = JSONArray()
        val cols = arrayOf(
            android.provider.CallLog.Calls.NUMBER, android.provider.CallLog.Calls.CACHED_NAME,
            android.provider.CallLog.Calls.TYPE, android.provider.CallLog.Calls.DATE,
            android.provider.CallLog.Calls.DURATION
        )
        contentResolver.query(android.provider.CallLog.Calls.CONTENT_URI, cols, null, null,
            android.provider.CallLog.Calls.DATE + " DESC")?.use { cur ->
            while (arr.length() < limit && cur.moveToNext()) {
                val kind = when (cur.getInt(2)) {
                    android.provider.CallLog.Calls.INCOMING_TYPE -> "in"
                    android.provider.CallLog.Calls.OUTGOING_TYPE -> "out"
                    android.provider.CallLog.Calls.MISSED_TYPE, android.provider.CallLog.Calls.REJECTED_TYPE -> "missed"
                    else -> continue // blocked, voicemail and the like
                }
                arr.put(JSONObject()
                    .put("number", cur.getString(0) ?: "")
                    .put("name", cur.getString(1) ?: "")
                    .put("kind", kind)
                    .put("time", cur.getLong(3))
                    .put("duration", cur.getLong(4)))
            }
        }
        return arr
    }

    private fun readSms(limit: Int): JSONArray {
        val arr = JSONArray()
        val cols = arrayOf("address", "body", "date", "type", "read")
        // inbox (1) and sent (2) only; filtering in the query keeps drafts and failed
        // messages from being scanned at all
        contentResolver.query(
            Uri.parse("content://sms"), cols, "type IN (1, 2)", null, "date DESC"
        )?.use { cur ->
            var n = 0
            while (n < limit && cur.moveToNext()) {
                val type = cur.getInt(3)
                arr.put(
                    JSONObject()
                        .put("address", cur.getString(0) ?: "")
                        .put("body", cur.getString(1) ?: "")
                        .put("time", cur.getLong(2))
                        .put("inbox", type == 1)
                        .put("read", cur.getInt(4) == 1) // so the laptop's unread texts match the phone
                )
                n++
            }
        }
        return arr
    }

    private fun contactName(number: String): String {
        if (number.isEmpty()) return ""
        return try {
            val uri = Uri.withAppendedPath(
                ContactsContract.PhoneLookup.CONTENT_FILTER_URI, Uri.encode(number)
            )
            var name = ""
            contentResolver.query(
                uri, arrayOf(ContactsContract.PhoneLookup.DISPLAY_NAME), null, null, null
            )?.use { cur ->
                if (cur.moveToFirst()) name = cur.getString(0) ?: ""
            }
            name
        } catch (e: Exception) {
            ""
        }
    }

    private fun wifiIp(): String {
        try {
            val ifaces = NetworkInterface.getNetworkInterfaces() ?: return ""
            // normal Wi-Fi, or this phone's own hotspot with the laptop on it
            for (ni in ifaces.toList().filter { Announce.rank(it.name) != null }.sortedBy { Announce.rank(it.name) }) {
                if (!ni.isUp || ni.isLoopback) continue
                for (a in ni.inetAddresses) {
                    if (a is Inet4Address && !a.isLoopbackAddress) return a.hostAddress ?: ""
                }
            }
        } catch (e: Exception) {
        }
        return ""
    }

    // ---------------------------------------------------------------- events

    @Suppress("DEPRECATION")
    private fun onPhoneState(i: Intent) {
        val state = i.getStringExtra(TelephonyManager.EXTRA_STATE) ?: return
        // With READ_CALL_LOG granted, Android sends every phone-state broadcast twice:
        // once without the number and once with it. Skip the bare ringing copy, or the
        // laptop opens the call panel as "Unknown number" before the real one arrives.
        if (state == TelephonyManager.EXTRA_STATE_RINGING &&
            !i.hasExtra(TelephonyManager.EXTRA_INCOMING_NUMBER) &&
            mayReadCallLog()
        ) return
        val num = i.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER) ?: ""
        when (state) {
            TelephonyManager.EXTRA_STATE_RINGING -> { callNames.ringing(num, System.currentTimeMillis()); sendCall("ringing") }
            TelephonyManager.EXTRA_STATE_OFFHOOK -> { callNames.talking(num); sendCall("offhook") }
            else -> { callNames.over(); sendCall("idle"); CallWire.end("over") }
        }
        watchCallLog()
    }

    private fun mayReadCallLog() = checkSelfPermission(android.Manifest.permission.READ_CALL_LOG) == PackageManager.PERMISSION_GRANTED

    /** Only while there are two calls: the call log says who is left (see [CallNames]). */
    private fun watchCallLog() {
        main.removeCallbacks(askLog)
        if (callNames.since == null || !mayReadCallLog()) {
            callLogWatch?.let { contentResolver.unregisterContentObserver(it) }
            callLogWatch = null
            return
        }
        if (callLogWatch == null) {
            val o = object : android.database.ContentObserver(main) { override fun onChange(self: Boolean) = askCallLog() }
            contentResolver.registerContentObserver(android.provider.CallLog.Calls.CONTENT_URI, true, o)
            callLogWatch = o
        }
        main.postDelayed(askLog, 1500) // nothing new in it by then: the second one is on
    }

    private fun askCallLog() {
        val since = callNames.since ?: return
        io.execute {
            val over = ArrayList<String>()
            try {
                contentResolver.query(android.provider.CallLog.Calls.CONTENT_URI, arrayOf(android.provider.CallLog.Calls.NUMBER),
                    android.provider.CallLog.Calls.DATE + " >= ?", arrayOf((since - 8000).toString()), null)?.use { cur ->
                    while (cur.moveToNext()) over.add(cur.getString(0) ?: "")
                }
            } catch (e: Exception) { return@execute }
            main.post {
                if (callNames.since != since) return@post // another call by now
                if (callNames.log(over)) sendCall("offhook")
                if (callNames.since == null) watchCallLog()
            }
        }
    }

    private fun sendCall(state: String) {
        send(
            JSONObject().put("t", "call").put("state", state)
                .put("number", callNames.now)
                .put("name", contactName(callNames.now))
        )
    }

    /**
     * Android only speaks up when a call starts, is answered or ends. A laptop that links in the
     * middle of one (or is back after a Wi-Fi blip) is told here; otherwise it would show nothing,
     * and offer no way to hang up, until the call is over. On the main thread, like the events
     * above, so it can't overtake the one that says the call has ended.
     */
    @Suppress("DEPRECATION")
    private fun sendCallNow() {
        if (checkSelfPermission(android.Manifest.permission.READ_PHONE_STATE) != PackageManager.PERMISSION_GRANTED) return
        when (getSystemService(TelephonyManager::class.java)?.callState) {
            TelephonyManager.CALL_STATE_RINGING -> sendCall("ringing")
            TelephonyManager.CALL_STATE_OFFHOOK -> {
                if (!callNames.inCall) callNames.talking("") // Nyx itself started in the middle of it: with whom, nobody says
                sendCall("offhook")
            }
            // it ended while no link could say so
            else -> if (!callNames.inCall) sendCall("idle")
        }
    }

    private fun onSmsReceived(i: Intent) {
        val msgs = Telephony.Sms.Intents.getMessagesFromIntent(i) ?: return
        if (msgs.isEmpty()) return
        val from = msgs[0].originatingAddress ?: ""
        val body = msgs.joinToString("") { it.messageBody ?: "" }
        send(
            JSONObject().put("t", "sms")
                .put("address", from)
                .put("name", contactName(from))
                .put("body", body)
                .put("time", System.currentTimeMillis())
                .put("inbox", true)
        )
    }
}
