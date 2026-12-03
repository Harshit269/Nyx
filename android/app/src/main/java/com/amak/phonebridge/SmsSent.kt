package com.amak.phonebridge

import android.app.Activity
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.telephony.SmsManager
import org.json.JSONObject

/**
 * Android's own report on a text sent for the laptop: the laptop hears "sent" only once the
 * network has taken every part of it, or why it didn't.
 */
object SmsSent {
    /** One text on its way: parts still unreported, and the first thing that went wrong. */
    class Waiting(val to: String, var left: Int, var error: Int = Activity.RESULT_OK)

    private const val MAX = 100
    private val waiting = LinkedHashMap<String, Waiting>()

    internal fun add(id: String, to: String, parts: Int) = synchronized(waiting) {
        waiting[id] = Waiting(to, parts)
        while (waiting.size > MAX) waiting.remove(waiting.keys.first())
    }

    /** One report per part. Only Nyx's own receiver can get them. */
    fun expect(c: Context, id: String, to: String, parts: Int): ArrayList<PendingIntent> {
        add(id, to, parts)
        return ArrayList((0 until parts).map { n ->
            val i = Intent(c, Report::class.java).setData(Uri.fromParts("nyxsms", id, n.toString()))
            PendingIntent.getBroadcast(c, n, i, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_ONE_SHOT)
        })
    }

    fun forget(id: String) { synchronized(waiting) { waiting.remove(id) } }

    /** Counts one part's report; the finished text once every part is in, else null. */
    fun report(id: String, code: Int): Waiting? = synchronized(waiting) {
        val w = waiting[id] ?: return null
        if (code != Activity.RESULT_OK && w.error == Activity.RESULT_OK) w.error = code
        if (--w.left > 0) return null
        waiting.remove(id)
        w
    }

    fun why(code: Int): String = when (code) {
        SmsManager.RESULT_ERROR_RADIO_OFF -> "The phone is in airplane mode."
        SmsManager.RESULT_ERROR_NO_SERVICE -> "The phone has no signal."
        SmsManager.RESULT_ERROR_LIMIT_EXCEEDED -> "Too many texts at once. Wait a little and try again."
        SmsManager.RESULT_ERROR_SHORT_CODE_NOT_ALLOWED, SmsManager.RESULT_ERROR_SHORT_CODE_NEVER_ALLOWED ->
            "Android doesn't let Nyx text this short number."
        else -> "The network didn't take it. Check your signal and balance."
    }

    class Report : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            val id = i.data?.schemeSpecificPart ?: return
            val w = report(id, resultCode) ?: return
            val ok = w.error == Activity.RESULT_OK
            LinkService.instance?.send(JSONObject().put("t", "sms_sent").put("id", id).put("to", w.to).put("ok", ok)
                .put("msg", if (ok) "" else why(w.error)))
        }
    }
}
