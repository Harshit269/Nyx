package com.amak.phonebridge

/**
 * Finds the web link in text shared to Nyx, so the laptop can open it in its browser.
 * Browsers share "Page title\nhttps://…"; anything with no link, or several, isn't a link share.
 */
object Links {
    const val MAX_LEN = 2048
    private val URL = Regex("""https?://[^\s<>"'`]+""", RegexOption.IGNORE_CASE)

    fun find(text: String?): String? {
        if (text.isNullOrBlank() || text.length > 4000) return null
        val all = URL.findAll(text).map { tidy(it.value) }.filter { it.length > 8 }.distinct().toList()
        return all.singleOrNull()?.takeIf { it.length <= MAX_LEN }
    }

    /** Drops sentence punctuation stuck to the end ("see https://x.com/a." -> "https://x.com/a"). */
    private fun tidy(u: String): String {
        var s = u.trimEnd('.', ',', '!', '?', ';', ':')
        // a closing bracket belongs to the link only if the link opened one (Wikipedia pages do)
        while ((s.endsWith(")") && s.count { it == ')' } > s.count { it == '(' }) ||
               (s.endsWith("]") && s.count { it == ']' } > s.count { it == '[' }))
            s = s.dropLast(1).trimEnd('.', ',', '!', '?', ';', ':')
        return s
    }
}
