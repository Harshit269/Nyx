package com.amak.phonebridge

import android.content.Context
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap

/**
 * The files on their way to the laptop, until it's known how each one went: the laptop answered, it
 * couldn't be sent, or the link it went over ended. [tell] hears that once for every file, by its own
 * name, on whichever thread found out. [write] puts one message on the link it's given, and only that one.
 */
class Outbox<L : Any>(
    private val link: () -> L?,
    private val write: (JSONObject, L) -> Boolean,
    private val tell: (f: FileShare.Outgoing, ok: Boolean, msg: String) -> Unit
) {
    private class Going(val file: FileShare.Outgoing, val on: Any?)
    private val going = ConcurrentHashMap<String, Going>()

    /** One after another. Blocks: run it on its own thread. */
    fun send(c: Context, files: List<FileShare.Outgoing>, laptop: String) {
        for (f in files) {
            val on = link()
            going[f.id] = Going(f, on)
            // once it's known how it went (the laptop said no, say), the rest of it would be for nothing
            val problem = FileShare.send(c, f, laptop) { m -> on != null && going.containsKey(f.id) && write(m, on) }
            if (problem != null) ended(f.id, false, problem)
        }
    }

    fun ended(id: String, ok: Boolean, msg: String) {
        going.remove(id)?.let { tell(it.file, ok, msg) }
    }

    /** What went over this link without an answer won't get one any more. */
    fun linkEnded(link: L) {
        for ((id, g) in going) if (g.on === link) ended(id, false, "The link dropped before the laptop said it arrived.")
    }
}
