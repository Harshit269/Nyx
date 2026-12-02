package com.amak.phonebridge

/** Which shortcuts Home shows, and in what order (ids, kept as one comma-separated line). */
object Shortcuts {
    const val MAX = 8 // two rows of four

    /** The saved choice, without anything this version doesn't have. Nothing saved yet: the first four. */
    fun parse(saved: String?, all: List<String>): List<String> =
        if (saved == null) all.take(4)
        else saved.split(',').filter { it in all }.distinct().take(MAX)

    fun add(now: List<String>, id: String) = if (id in now || now.size >= MAX) now else now + id

    fun move(now: List<String>, id: String, by: Int): List<String> {
        val from = now.indexOf(id)
        val to = from + by
        if (from < 0 || to !in now.indices) return now
        return now.toMutableList().also { it.add(to, it.removeAt(from)) }
    }
}
