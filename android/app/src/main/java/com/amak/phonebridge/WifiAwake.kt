package com.amak.phonebridge

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build

/**
 * Keeps Wi-Fi out of its power-saving naps while something live runs: mirroring, sound, mic,
 * camera, the mousepad, the controller. Asleep between packets, the phone delivers sound in
 * bursts and gaps, which the laptop hears as crackles and growing delay.
 */
object WifiAwake {
    /** [screenOff]: it goes on with the phone's screen dark, where Android 10 to 13 only honour the older kind. */
    fun take(c: Context, tag: String, screenOff: Boolean = false): WifiManager.WifiLock? = try {
        @Suppress("DEPRECATION")
        val mode = if (Build.VERSION.SDK_INT >= (if (screenOff) 34 else 29)) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
        c.applicationContext.getSystemService(WifiManager::class.java)
            .createWifiLock(mode, tag).also { it.setReferenceCounted(false); it.acquire() }
    } catch (e: Exception) { null }

    fun give(lock: WifiManager.WifiLock?) {
        try { lock?.let { if (it.isHeld) it.release() } } catch (e: Exception) {}
    }
}
