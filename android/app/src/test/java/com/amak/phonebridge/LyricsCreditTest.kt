package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class LyricsCreditTest {
    private fun of(by: String) = SongLyrics.credit(JSONObject("""{"by":$by}"""))

    @Test fun serviceAndSender() = assertEquals(
        listOf("Lyrics from " to "", "Unison" to "https://u.example/s", " · submitted by " to "", "Sam" to "https://u.example/c"),
        of("""{"name":"Unison","url":"https://u.example/s","who":"Sam","whoUrl":"https://u.example/c"}"""))

    @Test fun onlyWebPagesOpen() = assertEquals(
        listOf("Lyrics from " to "", "X" to ""), of("""{"name":"X","url":"intent://x","who":""}"""))

    @Test fun olderLaptop() = assertEquals(emptyList<Pair<String, String>>(), SongLyrics.credit(JSONObject("{}")))
}
