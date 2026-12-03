package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class RemoteHomeTest {
    @Test fun `the laptop's state, with nonsense kept in range`() {
        val s = PcState.parse(JSONObject("""{"vol":140,"bright":-9,"battery":55,"charging":true,"cpu":12,"mem":60,"memUsed":9.5,"memTotal":15.7,
            "top":[{"n":"chrome","cpu":900},{"n":"a","cpu":1},{"n":"b","cpu":1},{"n":"c","cpu":1}],"control":false}"""))
        assertEquals(100, s.volume); assertEquals(-1, s.brightness); assertEquals(55, s.battery)
        assertEquals(3, s.top.size); assertEquals(100, s.top[0].second)
        assertFalse(s.control); assertFalse(s.files)
        assertEquals(-1, PcState.parse(JSONObject("{}")).volume)
    }

    @Test fun `lyrics follow the song`() {
        val l = SongLyrics.parse(JSONObject("""{"timed":true,"lines":[{"s":1000,"e":2000,"x":"one two","w":[[1000,4],[1500,3]]},{"s":3000,"e":4000,"x":"three"}]}"""))!!
        assertEquals(-1, l.at(500)); assertEquals(0, l.at(1000)); assertEquals(0, l.at(2999)); assertEquals(1, l.at(9999))
        assertEquals(0, l.lines[0].sung(900)); assertEquals(4, l.lines[0].sung(1200)); assertEquals(7, l.lines[0].sung(1500))
        assertEquals(5, l.lines[1].sung(3000))
        assertNull(SongLyrics.parse(JSONObject("""{"none":true}""")))
        assertNull(SongLyrics.parse(JSONObject("""{"lines":[{"x":" "}]}""")))
    }

    @Test fun `where the song is`() {
        val s = LaptopMedia.State("t", "a", "", true, true, true, null, 60_000, 10_000, 1_000, true)
        assertEquals(15_000, s.now(6_000)); assertEquals(60_000, s.now(900_000))
        assertEquals(10_000, s.copy(playing = false).now(6_000)); assertEquals(0, s.copy(length = 0).now(6_000))
    }

    @Test fun `announcing is quick while it matters and rare with the screen off`() {
        assertEquals(2_000, Announce.pause(screenOn = true, sinceChange = 999_999, wanted = false))
        assertEquals(2_000, Announce.pause(screenOn = false, sinceChange = 10, wanted = false))
        assertEquals(10_000, Announce.pause(screenOn = false, sinceChange = 999_999, wanted = false))
    }

    @Test fun `Wi-Fi before the hotspot, and never mobile data`() {
        assertEquals(0, Announce.rank("wlan0"))
        for (n in listOf("ap0", "swlan0", "wlan1", "softap0", "ap_br_swlan0")) assertEquals(n, 1, Announce.rank(n))
        for (n in listOf("rmnet0", "rmnet_data1", "lo", "tun0", "dummy0", "p2p0", "eth0")) assertNull(n, Announce.rank(n))
    }

    @Test fun `what the laptop lists`() {
        val l = FilesActivity.parse(JSONObject("""{"items":[{"name":"Docs","dir":true,"folder":0},{"name":"a.txt","size":5},{"name":"../x"},{"name":""}]}"""))
        assertEquals(listOf("Docs", "a.txt"), l.map { it.name })
        assertEquals("a/b", FilesActivity.into("a", "b")); assertEquals("a", FilesActivity.up("a/b")); assertEquals("", FilesActivity.up("a"))
    }

    @Test fun `Home as arranged`() {
        val d = HomeCards.parse(null)
        assertEquals(HomeCards.ALL, d.map { it.id })
        val c = HomeCards.parse("music,volume:half,brightness:half,stats:half,controls:half,-log,what,music")
        assertEquals(listOf("music", "volume", "brightness", "stats", "controls", "log", "status", "shortcuts"), c.map { it.id })
        assertFalse("its buttons need the width", c.first { it.id == "controls" }.half)
        assertTrue(c.first { it.id == "log" }.hidden)
        assertEquals(listOf(listOf("music"), listOf("volume", "brightness"), listOf("stats"), listOf("controls"), listOf("status"), listOf("shortcuts")),
            HomeCards.rows(c).map { r -> r.map { it.id } })
        assertEquals(c, HomeCards.parse(HomeCards.save(c)))
    }

    @Test fun `moving, sizing and hiding cards`() {
        val d = HomeCards.parse(null)
        assertEquals(listOf("music", "volume", "status"), HomeCards.move(d, "status", "volume").take(3).map { it.id })
        assertEquals("log", HomeCards.move(d, "log", "status")[0].id)
        assertEquals(d, HomeCards.step(d, "status", -1))
        assertEquals(listOf("music", "status"), HomeCards.step(d, "status", 1).take(2).map { it.id })
        val h = HomeCards.hide(d, "music", true)
        assertEquals("volume", HomeCards.step(h, "status", 1)[0].id)
        assertEquals("music", HomeCards.hide(h, "music", false).last().id)
        assertTrue(HomeCards.size(d, "stats").first { it.id == "stats" }.half)
        assertEquals(d, HomeCards.size(d, "music"))
    }
}
