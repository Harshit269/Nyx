package com.amak.phonebridge

/** Home as you arranged it: which cards, in what order, and which take half the width. */
object HomeCards {
    data class Card(val id: String, val half: Boolean = false, val hidden: Boolean = false)

    val ALL = listOf("status", "music", "volume", "brightness", "shortcuts", "controls", "stats", "log")
    /** The others need the whole width for their buttons. */
    val CAN_HALVE = setOf("volume", "brightness", "shortcuts", "stats", "log")

    /** "music,volume:half,-log". A card this version doesn't know is left out; a new one is added at the end. */
    fun parse(saved: String?): List<Card> {
        val got = (saved ?: "").split(',').mapNotNull { s ->
            val id = s.removePrefix("-").substringBefore(':')
            if (id in ALL) Card(id, s.endsWith(":half") && id in CAN_HALVE, s.startsWith("-")) else null
        }.distinctBy { it.id }
        return got + ALL.filter { id -> got.none { it.id == id } }.map { Card(it) }
    }

    fun save(cards: List<Card>) = cards.joinToString(",") { (if (it.hidden) "-" else "") + it.id + (if (it.half) ":half" else "") }

    fun size(cards: List<Card>, id: String) = cards.map { if (it.id == id && id in CAN_HALVE) it.copy(half = !it.half) else it }

    /** Hidden ones go to the end, so showing one again puts it last. */
    fun hide(cards: List<Card>, id: String, hidden: Boolean): List<Card> {
        val c = cards.firstOrNull { it.id == id } ?: return cards
        val rest = cards.filter { it.id != id }
        val shown = rest.filter { !it.hidden }
        return shown + c.copy(hidden = hidden) + rest.filter { it.hidden }
    }

    /** Takes [id] to where [target] is; the ones between make room. */
    fun move(cards: List<Card>, id: String, target: String): List<Card> {
        val from = cards.indexOfFirst { it.id == id }
        val to = cards.indexOfFirst { it.id == target }
        if (from < 0 || to < 0 || from == to) return cards
        return cards.toMutableList().also { it.add(to, it.removeAt(from)) }
    }

    fun step(cards: List<Card>, id: String, by: Int): List<Card> {
        val shown = cards.filter { !it.hidden }
        val other = shown.getOrNull(shown.indexOfFirst { it.id == id } + by) ?: return cards
        return move(cards, id, other.id)
    }

    /** The rows: two halves next to each other share one; a half on its own gets all of it. */
    fun rows(cards: List<Card>): List<List<Card>> {
        val out = mutableListOf<MutableList<Card>>()
        for (c in cards.filter { !it.hidden }) {
            val last = out.lastOrNull()
            if (c.half && last != null && last.size == 1 && last[0].half) last.add(c) else out.add(mutableListOf(c))
        }
        return out
    }
}
