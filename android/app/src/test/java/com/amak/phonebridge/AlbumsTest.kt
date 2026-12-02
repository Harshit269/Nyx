package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AlbumsTest {
    @Test fun names() {
        assertEquals("Instagram", Albums.name("Instagram", "Pictures/Instagram/"))
        assertEquals("WhatsApp Images", Albums.name("WhatsApp Images", "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/"))
        assertEquals("WhatsApp Images · Sent", Albums.name("Sent", "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/Sent/"))
        assertEquals("Pictures", Albums.name("Pictures", "Pictures/"))
        assertEquals("Pictures", Albums.name("", ""))
        assertEquals("Trips", Albums.name("", "DCIM/Trips/"))
        assertEquals(60, Albums.name("x".repeat(300), "a/").length)
    }

    @Test fun kinds() {
        assertEquals("camera", Albums.kind("DCIM/Camera/"))
        assertEquals("shots", Albums.kind("Pictures/Screenshots/"))
        assertEquals("shots", Albums.kind("DCIM/Screenshots"))
        assertEquals("chat", Albums.kind("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/"))
        assertEquals("social", Albums.kind("Pictures/Instagram/"))
        assertEquals("download", Albums.kind("Download/"))
        assertEquals("folder", Albums.kind("Pictures/Trips/"))
        assertEquals("folder", Albums.kind(""))
    }

    @Test fun ids() {
        assertTrue(Albums.valid("all")); assertTrue(Albums.valid("-1739773001")); assertTrue(Albums.valid("42"))
        for (bad in listOf("", "1 OR 1=1", "--1", "../", "all ", "1".repeat(20))) assertFalse(bad, Albums.valid(bad))
    }
}
