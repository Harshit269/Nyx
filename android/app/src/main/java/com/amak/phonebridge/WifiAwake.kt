package com.amak.phonebridge

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build

/**
 * Keeps Wi-Fi out of its power-saving naps while a live stream (sound, mic, camera) runs.
 * Asleep between packets, the phone delivers sound in bursts and gaps, which the laptop
 * hears as crackles and growing delay. Mirroring already did this; now every stream does.
 */
object WifiAwake {
    fun take(c: Context, tag: String): WifiManager.WifiLock? = try {
        @Suppress("DEPRECATION")
        val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
        c.applicationContext.getSystemService(WifiManager::class.java)
            .createWifiLock(mode, tag).also { it.setReferenceCounted(false); it.acquire() }
    } catch (e: Exception) { null }

    fun give(lock: WifiManager.WifiLock?) {
        try { lock?.let { if (it.isHeld) it.release() } } catch (e: Exception) {}
    }
}
