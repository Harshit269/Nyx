package com.amak.phonebridge

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class LaptopSpeakerTest {
    private fun app(id: String, set: String = "auto") = JSONObject().put("id", id).put("name", id.uppercase()).put("set", set)
    private fun state(vararg apps: JSONObject) = JSONObject().put("way", "phone").put("apps", JSONArray(apps.toList()))

    @Test fun `what the laptop says is read`() {
        val s = LaptopSpeaker.read(state(app("spotify", "laptop"), app("vivaldi").put("phone", true)).put("split", false))
        assertEquals("phone", s.way)
        assertEquals(false, s.split)
        assertEquals(listOf("SPOTIFY" to "On the laptop", "VIVALDI" to "Here"), s.apps.map { it.name to it.where })
    }

    @Test fun `what makes no sense becomes the usual`() {
        val s = LaptopSpeaker.read(JSONObject().put("way", "sideways").put("apps", JSONArray().put("text").put(app("")).put(app("a", "elsewhere"))))
        assertEquals("window", s.way)
        assertTrue(s.split)
        assertEquals(listOf("auto"), s.apps.map { it.set })
        assertEquals(LaptopSpeaker.State("window", true, emptyList()), LaptopSpeaker.read(JSONObject()))
    }

    @Test fun `off is when nothing may play here`() {
        fun off(way: String, vararg apps: JSONObject) = LaptopSpeaker.read(state(*apps).put("way", way)).off
        assertTrue(off("laptop", app("vivaldi"), app("spotify", "laptop")))
        assertEquals(false, off("laptop", app("vivaldi", "phone")))
        assertEquals(false, off("window", app("spotify", "laptop")))
        assertEquals(false, LaptopSpeaker.read(state().put("way", "laptop").put("split", false)).off) // it plays on both then
    }

    @Test fun `an endless list is cut`() = assertEquals(24, LaptopSpeaker.read(state(*Array(100) { app("a$it") })).apps.size)

    @Test fun `tapping goes round`() {
        var set = "auto"
        val seen = List(3) { set.also { set = LaptopSpeaker.App("a", "A", false, set, false).next } }
        assertEquals(listOf("auto", "phone", "laptop"), seen)
        assertEquals("auto", set)
    }

    @Test fun `what can't be here says why`() {
        assertEquals("In a call: stays on the laptop", LaptopSpeaker.App("discord", "Discord", false, "auto", true).where)
        val (a, b) = LaptopSpeaker.read(state(app("a").put("kept", true), app("spotify").put("silent", true))).apps
        assertEquals("Can't be sent: stays on the laptop" to "Can't be sent", a.where to a.short)
        assertEquals("Its own volume is at 0" to "Volume is at 0", b.where to b.short)
    }
}
