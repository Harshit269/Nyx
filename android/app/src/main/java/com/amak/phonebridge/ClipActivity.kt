package com.amak.phonebridge

import android.app.Activity
import android.os.Bundle
import android.widget.Toast

/**
 * "Send clipboard": an invisible screen that opens for a moment, because Android only lets
 * the app in front read the clipboard. Reads it once it has focus, sends it, and closes.
 */
class ClipActivity : Activity() {
    private var done = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        overridePendingTransition(0, 0)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || done) return
        done = true
        val r = ClipShare.sendCurrent(this, onlyIfNew = false)
        Toast.makeText(applicationContext, ClipShare.say(r), Toast.LENGTH_SHORT).show()
        finish()
        overridePendingTransition(0, 0)
    }
}
