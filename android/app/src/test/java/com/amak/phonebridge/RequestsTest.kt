package com.amak.phonebridge

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RequestsTest {
    @After fun reset() = Requests.clear()

    @Test fun nothingPendingShowsNothing() {
        assertTrue(Requests.items.isEmpty())
        assertFalse(Requests.expire(0))
    }

    @Test fun answeredRequestShowsDoneThenGoes() {
        Requests.add("lock", "Lock", now = 0)
        assertTrue(Requests.finish("lock", ok = true, msg = "Locked.", now = 500))
        assertEquals(Requests.DONE, Requests.items[0].state)
        Requests.expire(3_000)
        assertEquals(1, Requests.items.size)        // still showing for a moment
        Requests.expire(7_000)
        assertTrue(Requests.items.isEmpty())        // then gone
    }

    @Test fun anAnswerNobodyOnScreenWaitsForIsKnown() {
        assertFalse(Requests.waits("lock"))         // pressed on the tile or the widget
        Requests.add("lock", "Lock", now = 0)
        assertTrue(Requests.waits("lock"))
        Requests.finish("lock", ok = false, msg = "Off.", now = 1)
        assertFalse(Requests.waits("lock"))
        assertTrue(Requests.waits("cancel"))
    }

    @Test fun wakeWithoutTheLaptopComingBackSaysWhy() {
        Requests.add("wake", "Wake", now = 0)
        assertFalse(Requests.expire(30_000))
        assertTrue(Requests.expire(Requests.WAKE_WAIT_MS))
        assertEquals(Requests.FAILED, Requests.items[0].state)
        assertTrue(Requests.items[0].msg.contains("didn't wake"))
    }

    @Test fun restartStaysCancellableDuringCountdown() {
        Requests.add("restart", "Restart", now = 0)
        Requests.finish("restart", ok = true, msg = "Restarting in 15 seconds.", now = 1_000)
        Requests.expire(10_000)
        assertEquals(1, Requests.items.size)
        Requests.expire(1_000 + Requests.COUNTDOWN_MS)
        assertTrue(Requests.items.isEmpty())
    }

    @Test fun answersGoToTheOldestWaitingOfThatKind() {
        val a = Requests.add("sleep", "Sleep", now = 0)
        val b = Requests.add("sleep", "Sleep", now = 10)
        Requests.finish("sleep", ok = false, msg = "No.", now = 20)
        assertEquals(Requests.FAILED, a.state)
        assertEquals(Requests.WAITING, b.state)
        assertFalse(Requests.finish("lock", ok = true, msg = "", now = 30))
    }

    @Test fun aBigFileMayTakeAsLongAsItNeeds() {
        Requests.add("file:a1", "Send film.mp4", now = 0)
        Requests.add("lock", "Lock", now = 0)
        assertTrue(Requests.expire(3 * 3_600_000L))
        assertEquals("a file isn't given up by the clock, everything else is",
            listOf(Requests.WAITING, Requests.FAILED), Requests.items.map { it.state })
        assertTrue(Requests.finish("file:a1", ok = true, msg = "Sent.", now = 4 * 3_600_000L))
        assertEquals(Requests.DONE, Requests.items.first().state)
    }

    private fun heard(json: String) = Requests.heard(org.json.JSONObject(json))
    private fun states() = Requests.items.map { it.kind + " " + it.state }

    @Test fun anAnswerCountsWithoutTheMainScreen() {
        for (k in listOf("lock", "wake", "link_wifi", "link_usb", "file:a1", "file:b2")) Requests.add(k, k)
        heard("""{"t":"pc_result","action":"lock","ok":true}""")
        heard("""{"t":"pc_result","action":"link_usb","ok":false,"msg":"No cable."}""")
        heard("""{"t":"file_done","id":"b2","ok":false,"msg":"The laptop is out of disk space."}""")
        assertEquals(listOf("lock done", "wake waiting", "link_wifi waiting", "link_usb failed", "file:a1 waiting", "file:b2 failed"), states())
        heard("""{"t":"link","kind":""}""") // the link ended: says nothing about these
        assertEquals("wake waiting", states()[1])
        heard("""{"t":"link","kind":"Wi-Fi"}""")
        heard("""{"t":"file_done","id":"a1","ok":true,"msg":"Saved on the laptop."}""")
        assertEquals(listOf("lock done", "wake done", "link_wifi done", "link_usb failed", "file:a1 done", "file:b2 failed"), states())
        assertEquals("Sent.", Requests.items[4].msg)
    }

    @Test fun onlyAnAwakeLaptopSendsItsLog() {
        Requests.add("wake", "Wake")
        heard("""{"t":"power_log","items":[]}""")
        assertEquals(listOf("wake done"), states())
    }

    @Test fun aStoppedCountdownIsSaidOnTheRestartLine() {
        Requests.add("restart", "Restart")
        heard("""{"t":"pc_result","action":"restart","ok":true}""")
        assertTrue(Requests.items[0].cancelUntil > 0)
        heard("""{"t":"pc_result","action":"cancel","ok":true}""")
        assertEquals("Cancelled.", Requests.items[0].msg)
        assertEquals(0L, Requests.items[0].cancelUntil)
    }
}
