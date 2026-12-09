package com.amak.phonebridge

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class FocusTest {
    @Test
    fun readsTheLaptopsFocus() {
        val f = PcState.parseFocus(JSONObject("""{"t":"focus","on":true,"until":1765000000000,"byPhone":false,"held":3}"""))
        assertEquals(PcState.Focus(true, 1765000000000, false, 3), f)
    }

    @Test
    fun oddValuesAreKeptSane() {
        assertEquals(PcState.Focus(), PcState.parseFocus(JSONObject("""{"t":"focus"}""")))
        val f = PcState.parseFocus(JSONObject("""{"on":true,"until":-5,"held":-2}"""))
        assertEquals(0L, f.until)
        assertEquals(0, f.held)
    }
}
