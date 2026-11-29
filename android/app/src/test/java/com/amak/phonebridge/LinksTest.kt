package com.amak.phonebridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class LinksTest {
    @Test fun plainLink() = assertEquals("https://example.com/a?b=1", Links.find("https://example.com/a?b=1"))

    @Test fun browserShareWithTitle() =
        assertEquals("https://news.example.org/story", Links.find("A big story\nhttps://news.example.org/story"))

    @Test fun trailingPunctuationDropped() =
        assertEquals("https://example.com/page", Links.find("look at https://example.com/page."))

    @Test fun wikipediaBracketsKept() =
        assertEquals("https://en.wikipedia.org/wiki/Mercury_(planet)",
            Links.find("(https://en.wikipedia.org/wiki/Mercury_(planet))"))

    @Test fun noLink() = assertNull(Links.find("just a note to self"))

    @Test fun twoDifferentLinksIsNotALinkShare() =
        assertNull(Links.find("https://a.example.com and https://b.example.com"))

    @Test fun sameLinkTwiceCountsOnce() =
        assertEquals("https://a.example.com/x", Links.find("https://a.example.com/x https://a.example.com/x"))

    @Test fun otherSchemesIgnored() {
        assertNull(Links.find("javascript:alert(1)"))
        assertNull(Links.find("file:///sdcard/secret.txt"))
    }

    @Test fun tooLongIgnored() = assertNull(Links.find("https://example.com/" + "a".repeat(Links.MAX_LEN)))
}
