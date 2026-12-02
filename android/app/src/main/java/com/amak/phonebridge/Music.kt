package com.amak.phonebridge

import android.content.Context

/** The music switches in Nyx's settings on the phone. On until you switch them off. */
object Music {
    private fun p(c: Context) = c.getSharedPreferences("music", Context.MODE_PRIVATE)

    /** The laptop's music here: the card in Nyx and Android's media controls. */
    fun laptopHere(c: Context) = p(c).getBoolean("laptop_here", true)

    /** This phone's music on the laptop: what's playing, and play/pause/skip from there. */
    fun phoneThere(c: Context) = p(c).getBoolean("phone_there", true)

    /** Looking a YouTube video's picture up on youtube.com when the app gives none. */
    fun ytCovers(c: Context) = p(c).getBoolean("yt_covers", true)

    fun setYtCovers(c: Context, on: Boolean) = p(c).edit().putBoolean("yt_covers", on).apply()
    fun setLaptopHere(c: Context, on: Boolean) = p(c).edit().putBoolean("laptop_here", on).apply()
    fun setPhoneThere(c: Context, on: Boolean) = p(c).edit().putBoolean("phone_there", on).apply()
}
