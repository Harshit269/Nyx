package com.amak.phonebridge

/** The names and kinds of the phone's photo albums (no Android in here). */
object Albums {
    const val ALL = "all"
    const val PAGE = 60

    /** A folder's name alone often says little ("Sent", "Images"): then the one above it helps. */
    private val vague = setOf("sent", "images", "image", "private", "pictures", "photos", "media", "files", "camera roll", "saved", "0")

    /** @param path the folder, like "Pictures/Instagram/". */
    fun name(bucket: String, path: String): String {
        val parts = path.trim('/').split('/').filter { it.isNotBlank() }
        // a picture straight in the phone's top folder has no folder name (Android may say "0"):
        // "Pictures" would look like the real Pictures album
        if (parts.isEmpty() && (bucket.isBlank() || bucket == "0")) return "Phone storage"
        val own = bucket.ifBlank { parts.lastOrNull() ?: "Phone storage" }
        val above = parts.dropLast(1).lastOrNull()
        val text = if (own.lowercase() in vague && above != null && !above.equals(own, true)) "$above · $own" else own
        return text.take(60)
    }

    /** What the laptop draws beside it. */
    fun kind(path: String): String {
        val p = "/" + path.trim('/').lowercase() + "/"
        return when {
            "screenshot" in p -> "shots"
            "/dcim/camera/" in p -> "camera"
            "whatsapp" in p -> "chat"
            "telegram" in p || "messages" in p || "signal" in p -> "chat"
            "instagram" in p || "snapchat" in p || "facebook" in p || "reddit" in p || "twitter" in p || "pinterest" in p -> "social"
            "download" in p -> "download"
            else -> "folder"
        }
    }

    /** Camera first, then screenshots, then whichever got a picture last. */
    fun order(kind: String) = when (kind) { "camera" -> 0; "shots" -> 1; else -> 2 }

    /** Android's number for a folder, or every picture. */
    fun valid(id: String) = id == ALL || id.matches(Regex("-?[0-9]{1,19}"))
}
