package com.amak.phonebridge

import android.content.Context
import android.content.res.Configuration

/** Light or dark: whatever the phone uses, unless one was picked. */
object Looks {
    const val AUTO = "auto"
    const val LIGHT = "light"
    const val DARK = "dark"

    private fun prefs(c: Context) = c.getSharedPreferences("ui", Context.MODE_PRIVATE)

    fun get(c: Context): String = known(prefs(c).getString("looks", null))
    fun set(c: Context, v: String) = prefs(c).edit().putString("looks", known(v)).apply()

    fun known(v: String?) = if (v == LIGHT || v == DARK) v else AUTO
    fun next(v: String) = when (v) { AUTO -> LIGHT; LIGHT -> DARK; else -> AUTO }
    fun label(v: String) = when (v) { LIGHT -> "Light"; DARK -> "Dark"; else -> "Same as phone" }

    /** The phone's uiMode with the picked light or dark in it. */
    fun mode(v: String, uiMode: Int): Int {
        val night = when (v) {
            LIGHT -> Configuration.UI_MODE_NIGHT_NO
            DARK -> Configuration.UI_MODE_NIGHT_YES
            else -> return uiMode
        }
        return (uiMode and Configuration.UI_MODE_NIGHT_MASK.inv()) or night
    }
}
