package com.amak.phonebridge

import android.os.SystemClock

/** When the phone announces itself, when it takes a pairing request, and which network it's reached on. */
object Announce {
    const val PAIR_MS = 120_000L
    private const val FAST_MS = 60_000L

    @Volatile private var pairUntil = 0L
    @Volatile private var changedAt = 0L
    /** Nyx is on screen. */
    @Volatile var inFront = false

    /** You pressed Pair: for two minutes a laptop may ask. */
    fun openPairing() { pairUntil = SystemClock.elapsedRealtime() + PAIR_MS; changedAt = SystemClock.elapsedRealtime() }
    fun closePairing() { pairUntil = 0 }
    fun pairingLeft(): Long = (pairUntil - SystemClock.elapsedRealtime()).coerceAtLeast(0)

    /** The network changed or the link just ended: the laptop should hear soon. */
    fun hurry() { changedAt = SystemClock.elapsedRealtime() }

    /** With nothing paired yet, having Nyx open counts as wanting to. */
    fun mayPair(paired: Int) = pairingLeft() > 0 || (paired == 0 && inFront)

    fun pause(screenOn: Boolean): Long =
        pause(screenOn, SystemClock.elapsedRealtime() - changedAt, pairingLeft() > 0 || inFront)

    /** How long until the next announcement: often while it matters, rarely with the screen off. */
    fun pause(screenOn: Boolean, sinceChange: Long, wanted: Boolean): Long =
        if (wanted || screenOn || sinceChange < FAST_MS) 2_000 else 10_000

    /** Normal Wi-Fi first; then the phone's own hotspot, where the laptop is this phone's guest. */
    fun rank(name: String): Int? = when {
        name == "wlan0" -> 0
        name.matches(Regex("(ap|swlan|softap|ap_br_.*|wlan)\\d*.*")) && !name.startsWith("wlan0") -> 1
        else -> null
    }
}
