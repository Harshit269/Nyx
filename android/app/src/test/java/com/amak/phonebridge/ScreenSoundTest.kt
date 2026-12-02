package com.amak.phonebridge

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ScreenSoundTest {
    @Test fun `a little waiting is played`() = assertFalse(ScreenSound.skip(5 * ScreenSound.FRAME, false))
    @Test fun `far behind is skipped`() = assertTrue(ScreenSound.skip(11 * ScreenSound.FRAME, false))
    @Test fun `skipping goes on until nearly caught up`() {
        assertTrue(ScreenSound.skip(5 * ScreenSound.FRAME, true))
        assertFalse(ScreenSound.skip(4 * ScreenSound.FRAME, true))
    }
}
