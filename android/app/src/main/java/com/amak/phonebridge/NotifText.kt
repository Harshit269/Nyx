package com.amak.phonebridge

/** A notification's text when it holds more than one thing. */
object NotifText {
    private const val MOST = 12
    private const val LONGEST = 4000

    /** The newest few messages, oldest first. In a group each says who sent it. */
    fun chat(msgs: List<Pair<String, String>>, group: Boolean): String =
        msgs.filter { it.second.isNotBlank() }.takeLast(MOST)
            .joinToString("\n") { (who, text) -> if (group && who.isNotBlank()) "$who: ${text.trim()}" else text.trim() }
            .take(LONGEST)

    /** Android's importance for "shown without a sound": low (2) and min (1). 0 isn't shown at all, below that is unknown. */
    fun silent(importance: Int) = importance in 1..2

    fun lines(lines: List<String>): String =
        lines.filter { it.isNotBlank() }.takeLast(MOST).joinToString("\n") { it.trim() }.take(LONGEST)
}
