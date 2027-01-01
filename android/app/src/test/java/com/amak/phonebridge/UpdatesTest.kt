package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.File
import java.io.IOException
import java.security.MessageDigest

class UpdatesTest {
    private val hash = "a".repeat(64)

    private fun json(tag: String = "v1.6.0", url: String = Updates.RELEASES + "download/$tag/" + Updates.ASSET, digest: String = "sha256:$hash",
                     state: String = "uploaded", size: Long = 1000, draft: Boolean = false, pre: Boolean = false, name: String = Updates.ASSET) =
        """{"tag_name":"$tag","draft":$draft,"prerelease":$pre,"assets":[{"name":"$name","state":"$state","size":$size,"digest":"$digest","browser_download_url":"$url"}]}"""

    @Test fun readsARelease() {
        val r = Updates.parse(json())!!
        assertEquals("1.6.0", r.version)
        assertEquals(hash, r.sha256)
        assertEquals("https://github.com/Harshit269/Nyx/releases/tag/v1.6.0", r.page)
    }

    @Test fun comparesNumbersNotText() {
        assertTrue(Updates.newer("1.10.0", "1.9.9"))
        assertTrue(Updates.newer("1.5.1", "1.5.0"))
        assertTrue(Updates.newer("2.0", "1.99.99"))
        assertFalse(Updates.newer("1.5.0", "1.5.0"))
        assertFalse(Updates.newer("1.4.1", "1.5.0"))
        assertFalse(Updates.newer("nonsense", "1.5.0"))
    }

    @Test fun unfinishedOrOddReleasesAreIgnored() {
        assertNull(Updates.parse(json(draft = true)))
        assertNull(Updates.parse(json(pre = true)))
        assertNull(Updates.parse(json(state = "starter")))
        assertNull(Updates.parse(json(name = "other.apk")))
        assertNull(Updates.parse(json(digest = "")))
        assertNull(Updates.parse(json(size = 0)))
        assertNull(Updates.parse(json(size = 999_000_000_000)))
        assertNull(Updates.parse(json(url = "https://evil.example/Nyx-phone.apk")))
        assertNull(Updates.parse(json(tag = "v1.6.0-beta")))
        assertNull(Updates.parse(json(tag = "v1.6.0/../x")))
        assertNull(Updates.parse("not json"))
    }

    private fun save(size: Int, sha: String? = null): File {
        val data = ByteArray(200_000) { (it % 251).toByte() }
        val to = File.createTempFile("nyx", ".apk")
        val real = MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }
        try { Updates.save(ByteArrayInputStream(data), size.toLong(), sha ?: real, to) {} }
        catch (e: IOException) { assertFalse(to.exists()); throw e }
        return to
    }

    @Test fun onlyTheExactFileIsKept() {
        assertEquals(200_000L, save(200_000).also { it.deleteOnExit() }.length())
        assertThrows(IOException::class.java) { save(200_001) }
        assertThrows(IOException::class.java) { save(199_999) }
        assertThrows(IOException::class.java) { save(200_000, hash) }
    }

    @Test fun afterAndroidsSwitchTheUpdateGoesOnByItselfButNotMuchLater() {
        assertTrue(Updates.carryOn(askedAt = 1_000, now = 61_000))
        assertFalse("nobody was sent to the switch", Updates.carryOn(askedAt = 0, now = 61_000))
        assertFalse("half an hour later it would come as a surprise", Updates.carryOn(askedAt = 1_000, now = 1_801_000))
        assertFalse("the phone restarted meanwhile", Updates.carryOn(askedAt = 900_000, now = 5_000))
    }
}
