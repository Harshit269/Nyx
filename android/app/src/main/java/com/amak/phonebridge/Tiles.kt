package com.amak.phonebridge

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.Intent
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService

/** Nyx's buttons in Quick Settings. Grey while no laptop is linked. */
abstract class NyxTile : TileService() {
    protected fun linked() = LinkService.instance != null && LinkService.linkKind.isNotEmpty()
    protected open fun active() = false

    override fun onStartListening() {
        super.onStartListening()
        paint()
    }

    protected fun paint() {
        val t = qsTile ?: return
        t.state = if (!linked()) Tile.STATE_UNAVAILABLE else if (active()) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
        t.updateTile()
    }
}

class LockTile : NyxTile() {
    override fun onClick() {
        super.onClick()
        // locking is safe from anywhere, so the phone needn't be unlocked for it
        if (linked()) LinkService.instance?.laptopCommand("lock")
    }
}

class FindTile : NyxTile() {
    override fun active() = PcState.ringing
    override fun onClick() {
        super.onClick()
        PcState.find(!PcState.ringing)
        paint()
    }
}

/** Focus on the laptop: an hour without pop-ups from this phone, or end it. */
class FocusTile : NyxTile() {
    override fun active() = PcState.focus.on
    override fun onStartListening() {
        super.onStartListening()
        live = this
        sub()
    }

    override fun onStopListening() {
        if (live === this) live = null
        super.onStopListening()
    }

    override fun onClick() {
        super.onClick()
        val f = PcState.focus
        // on because the phone is on Do Not Disturb: that's ended on the phone, not here
        if (f.on && f.byPhone) return
        PcState.setFocus(!f.on, FocusTimes.second(this))
    }

    private fun sub() {
        if (Build.VERSION.SDK_INT < 29) return
        val t = qsTile ?: return
        val f = PcState.focus
        t.subtitle = when {
            !linked() -> null
            !f.on -> FocusDial.label(FocusTimes.second(this))
            f.byPhone -> "With Do Not Disturb"
            f.until > 0 -> "Until " + (if (android.text.format.DateUtils.isToday(f.until)) "" else java.text.SimpleDateFormat("EEE ", java.util.Locale.getDefault()).format(java.util.Date(f.until))) +
                android.text.format.DateFormat.getTimeFormat(this).format(java.util.Date(f.until))
            else -> "On"
        }
        t.updateTile()
    }

    companion object {
        /** Showing right now (Quick Settings is open). */
        @Volatile private var live: FocusTile? = null

        /** The laptop said something changed: repaint now if it's showing, else when it's next shown. */
        fun refresh() {
            live?.let { it.paint(); it.sub(); return }
            val c = LinkService.instance ?: return
            try { requestListeningState(c, android.content.ComponentName(c, FocusTile::class.java)) } catch (e: Exception) {}
        }
    }
}

class PadTile : NyxTile() {
    override fun onClick() {
        super.onClick()
        // the pointer is control of the laptop: not from a locked phone
        if (isLocked) unlockAndRun { open() } else open()
    }

    @SuppressLint("StartActivityAndCollapseDeprecated")
    @Suppress("DEPRECATION")
    private fun open() {
        val i = Intent(this, TouchpadActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT >= 34) startActivityAndCollapse(PendingIntent.getActivity(this, 0, i, PendingIntent.FLAG_IMMUTABLE))
        else startActivityAndCollapse(i)
    }
}
