package com.amak.phonebridge

import com.amak.phonebridge.CallSound.Seen
import com.amak.phonebridge.CallSound.State
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class CallSoundTest {
    private val fine = Seen(bluetooth = true, allowed = true, paired = true, linked = true, sound = false)

    @Test fun one_thing_at_a_time_in_the_order_you_would_fix_them() {
        assertEquals(State.UNKNOWN, CallSound.state(null, fine))
        assertEquals(State.OFF, CallSound.state(false, fine))
        assertEquals(State.BLUETOOTH_OFF, CallSound.state(true, Seen(false, false, false, false, false)))
        assertEquals(State.NOT_ALLOWED, CallSound.state(true, Seen(true, false, false, false, false)))
        assertEquals(State.NOT_PAIRED, CallSound.state(true, fine.copy(paired = false, linked = false)))
        assertEquals(State.NOT_CONNECTED, CallSound.state(true, fine.copy(linked = false)))
        assertEquals(State.READY, CallSound.state(true, fine))
        assertEquals(State.IN_USE, CallSound.state(true, fine.copy(sound = true)))
    }

    @Test fun over_wi_fi_or_the_cable_bluetooth_doesnt_matter() {
        val off = Seen(bluetooth = false, allowed = false, paired = false, linked = false, sound = false, wire = true)
        assertEquals(State.OFF, CallSound.state(false, off))
        assertEquals(State.PLUG_IN, CallSound.state(true, off))
        assertEquals(State.WIRE_READY, CallSound.state(true, off.copy(helper = true)))
        assertEquals(State.NO_NETWORK, CallSound.state(true, off.copy(helper = true, net = false))) // linked over Bluetooth only
        assertEquals(State.WIRE_IN_USE, CallSound.state(true, off.copy(helper = true, wireOn = true)))
        assertEquals(State.READY, CallSound.state(true, fine.copy(helper = true))) // the laptop is set to Bluetooth
        assertEquals(State.READY, CallSound.state(true, fine.copy(wire = true))) // not plugged in yet, but Bluetooth works
        assertEquals(State.PLUG_IN, CallSound.state(true, fine.copy(wire = true, linked = false)))
        assertTrue(CallSound.words(State.PLUG_IN, "", true, debugging = false).startsWith("First switch on USB debugging"))
        for (s in listOf(State.PLUG_IN, State.NO_NETWORK, State.WIRE_READY, State.WIRE_IN_USE)) assertTrue(CallSound.words(s, "HOME-PC", true).contains("HOME-PC"))
    }

    @Test fun every_state_has_words_and_names_the_laptop_when_it_can() {
        for (s in State.values()) assertTrue(s.name, CallSound.words(s, "HOME-PC", true).length > 20)
        assertTrue(CallSound.words(State.NOT_PAIRED, "HOME-PC", true).contains("pick HOME-PC"))
        assertTrue(CallSound.words(State.NOT_PAIRED, "", true).contains("your laptop"))
        assertTrue(CallSound.words(State.UNKNOWN, "", false).startsWith("Link your laptop"))
    }
}
