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
