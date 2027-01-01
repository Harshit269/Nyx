package com.amak.phonebridge

/**
 * Who the laptop shows during a call. Android tells an app only "ringing", "talking" or "nothing",
 * with the newest number. When a second call comes in the middle of a first, "talking" can be
 * either of the two; the call log settles it, because a call gets in there the moment it's over.
 */
class CallNames {
    /** Whose call it is; empty when that can't be told right now. */
    var now = ""
        private set
    /** When the second of two calls began: from then on the call log says who is left. Null with one call. */
    var since: Long? = null
        private set
    private var first = ""
    private var second = ""
    private var rings = false
    @Volatile private var talking = false

    /** You're in a call, whatever else is ringing. */
    val inCall get() = talking

    fun ringing(number: String, at: Long) {
        if (talking && since == null) add(number, at)
        rings = true
        now = number
    }

    fun talking(number: String) {
        rings = false
        talking = true
        // the second one was picked up, turned down or gave up: the log knows (see log)
        now = if (since != null) "" else number.ifEmpty { now }
    }

    /** Dialled from the laptop. False when nothing was on: Android will say it itself. During a call it says nothing about a second one. */
    fun dialled(number: String, at: Long): Boolean {
        if (!talking || rings) return false
        if (since == null) add(number, at)
        now = number
        return true
    }

    private fun add(number: String, at: Long) { first = now; second = number; since = at }

    /** The calls the log has since then, by number. True when somebody else is to be shown now. */
    fun log(over: List<String>): Boolean {
        if (since == null || rings) return false
        val before = now
        if (over.any { plain(it) == plain(second) }) { now = first; since = null } else now = second
        return now != before
    }

    /** As dialled: "98765 43210" and "9876543210" are the same one. */
    private fun plain(number: String) = number.filter { it.isDigit() || it in "+*#" }

    fun over() { now = ""; first = ""; second = ""; since = null; rings = false; talking = false }
}
