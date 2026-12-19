package com.amak.phonebridge

import org.json.JSONArray
import org.json.JSONObject

/** The words of the song on the laptop, as the laptop found them. Times are in milliseconds. */
class SongLyrics(val lines: List<Line>, val timed: Boolean) {
    /** [words] is when each starts and how many letters it has; empty when only the line is timed. */
    class Line(val text: String, val start: Int, val end: Int, val words: List<Pair<Int, Int>>) {
        /** How many letters have been sung by then. */
        fun sung(ms: Long): Int {
            if (ms < start) return 0
            if (words.isEmpty()) return text.length
            var n = 0
            for ((at, len) in words) { if (at > ms) break; n += len }
            return n.coerceAtMost(text.length)
        }
    }

    /** The line being sung (the last that has started), or -1 before the first. */
    fun at(ms: Long): Int {
        var lo = 0
        var hi = lines.size
        while (lo < hi) { val mid = (lo + hi) / 2; if (lines[mid].start <= ms) lo = mid + 1 else hi = mid }
        return lo - 1
    }

    companion object {
        /** "Lyrics from Unison · submitted by someone": each piece and the page it opens ("" for plain words). */
        fun credit(o: JSONObject): List<Pair<String, String>> {
            val b = o.optJSONObject("by") ?: return emptyList()
            fun link(k: String) = b.optString(k).takeIf { it.startsWith("https://") && it.length <= 300 } ?: ""
            val name = b.optString("name").take(60)
            if (name.isEmpty()) return emptyList()
            val who = b.optString("who").take(60)
            return listOf("Lyrics from " to "", name to link("url")) +
                if (who.isEmpty()) emptyList() else listOf(" · submitted by " to "", who to link("whoUrl"))
        }

        fun parse(o: JSONObject): SongLyrics? {
            val a = o.optJSONArray("lines") ?: return null
            val lines = (0 until minOf(a.length(), 1000)).mapNotNull { a.optJSONObject(it) }.map { l ->
                val w = l.optJSONArray("w") ?: JSONArray()
                Line(l.optString("x").take(300), l.optInt("s"), l.optInt("e"),
                    (0 until minOf(w.length(), 300)).mapNotNull { w.optJSONArray(it) }.map { it.optInt(0) to it.optInt(1).coerceIn(0, 300) })
            }
            return if (lines.any { it.text.isNotBlank() }) SongLyrics(lines, o.optBoolean("timed")) else null
        }
    }
}
