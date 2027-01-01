package com.amak.phonebridge

import com.amak.phonebridge.HangUp.What
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class HangUpTest {
    @Test fun `hang up ends the call you are in, even if somebody starts ringing just then`() {
        assertEquals(What.YOUR_CALL, HangUp.what(decline = false, rings = false, busy = true))
        assertEquals(What.YOUR_CALL, HangUp.what(decline = false, rings = true, busy = true))
    }

    @Test fun `declining the only caller is what Android itself does`() =
        assertEquals(What.YOUR_CALL, HangUp.what(decline = true, rings = true, busy = false))

    @Test fun `declining a second caller never touches the call you are in`() {
        assertEquals(What.THE_RINGING_ONE, HangUp.what(decline = true, rings = true, busy = true))
        assertEquals("that caller has just given up", What.NOTHING, HangUp.what(decline = true, rings = false, busy = true))
    }

    @Test fun `an older laptop does not say which button it was, so what rings decides`() {
        assertEquals(What.YOUR_CALL, HangUp.what(decline = null, rings = false, busy = true))
        assertEquals(What.YOUR_CALL, HangUp.what(decline = null, rings = true, busy = false))
        assertEquals(What.THE_RINGING_ONE, HangUp.what(decline = null, rings = true, busy = true))
    }

    @Test fun `only the phone's own ringing calls`() {
        assertTrue(HangUp.isPhoneApp("com.google.android.dialer", "com.google.android.dialer"))
        assertTrue("Samsung shows calls in another app than the dialer", HangUp.isPhoneApp("com.samsung.android.incallui", "com.samsung.android.dialer"))
        assertFalse(HangUp.isPhoneApp("com.whatsapp", "com.google.android.dialer"))
        assertFalse(HangUp.isPhoneApp("com.whatsapp", null))
    }
}
