package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class YtCoverTest {
    private fun video(id: String, title: String, by: String, len: String) =
        """{"videoRenderer":{"videoId":"$id","title":{"runs":[{"text":"$title"}]},"ownerText":{"runs":[{"text":"$by"}]},"lengthText":{"simpleText":"$len"}}}"""
    private val answer = """{"contents":[${video("aaaaaaaaaaa", "Night drive", "Someone else", "3:00")},
        ${video("bbbbbbbbbbb", "Night drive part 2", "Bean", "3:00")},${video("ccccccccccc", "Night  Drive", "bean", "1:00:00")},
        ${video("ddddddddddd", "Night drive", "Bean", "3:01")},${video("../../evil.", "Other", "Bean", "1:00")}]}"""

    @Test fun theSameTitleChannelAndLength() = assertEquals("ddddddddddd", YtCover.find(answer, "Night drive", "Bean", 180))
    @Test fun anAdsLength() = assertEquals("ccccccccccc", YtCover.find(answer, "Night drive", "Bean", 15))
    @Test fun lengthUnknown() = assertEquals("ccccccccccc", YtCover.find(answer, "Night drive", "Bean", 0))
    @Test fun noGuessing() = assertNull(YtCover.find(answer, "Night driv", "Bean", 180))
    @Test fun badIdsAreRefused() = assertNull(YtCover.find(answer, "Other", "Bean", 60))
    @Test fun junk() { assertNull(YtCover.find("<html>", "a", "b", 0)); assertNull(YtCover.find("", "a", "b", 0)) }
    @Test fun lengths() { assertEquals(3723L, YtCover.length("1:02:03")); assertEquals(19L, YtCover.length("0:19")); assertNull(YtCover.length("LIVE")) }
}
