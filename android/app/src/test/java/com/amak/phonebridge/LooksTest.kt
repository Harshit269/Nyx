package com.amak.phonebridge

import android.content.res.Configuration
import org.junit.Assert.assertEquals
import org.junit.Test

class LooksTest {
    private val phone = Configuration.UI_MODE_TYPE_NORMAL or Configuration.UI_MODE_NIGHT_YES

    @Test fun `follows the phone until picked`() {
        assertEquals(Looks.AUTO, Looks.known(null))
        assertEquals(Looks.AUTO, Looks.known("pink"))
        assertEquals(phone, Looks.mode(Looks.AUTO, phone))
    }
    @Test fun `a pick changes only light and dark`() {
        assertEquals(Configuration.UI_MODE_TYPE_NORMAL or Configuration.UI_MODE_NIGHT_NO, Looks.mode(Looks.LIGHT, phone))
        assertEquals(phone, Looks.mode(Looks.DARK, phone))
    }
    @Test fun `the setting goes round`() =
        assertEquals(Looks.AUTO, Looks.next(Looks.next(Looks.next(Looks.AUTO))))
}
