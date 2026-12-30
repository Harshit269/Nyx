package com.amak.phonebridge

import com.amak.phonebridge.NowPlaying.Side
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NowPlayingTest {
    private val now = 1_000_000L
    private fun pick(phone: Side?, laptop: Side?, shown: String = "") = NowPlaying.choose(phone, laptop, shown, now)

    @Test fun nothing_anywhere_shows_no_phone_song() = assertFalse(pick(null, null))
    @Test fun only_the_phone_plays() = assertTrue(pick(Side(true, 5), null))
    @Test fun only_the_laptop_plays() = assertFalse(pick(null, Side(true, 5)))
    @Test fun the_one_playing_wins_over_a_paused_one() {
        assertTrue(pick(Side(true, 1), Side(false, 9)))
        assertFalse(pick(Side(false, 9), Side(true, 1)))
    }
    @Test fun both_playing_the_last_started_wins() {
        assertTrue(pick(Side(true, 9), Side(true, 1)))
        assertFalse(pick(Side(true, 1), Side(true, 9)))
    }
    @Test fun both_paused_the_card_stays() {
        assertTrue(pick(Side(false, 1), Side(false, 2), "phone"))
        assertFalse(pick(Side(false, 2), Side(false, 1), "laptop"))
    }
    @Test fun just_paused_on_the_card_stays() = assertTrue(pick(Side(false, 500, now - 5_000), Side(true, 100), "phone"))
    @Test fun paused_over_a_minute_gives_way() = assertFalse(pick(Side(false, 500, now - 61_000), Side(true, 100), "phone"))
    @Test fun started_after_the_pause_takes_over() = assertFalse(pick(Side(false, 500, now - 5_000), Side(true, now - 1_000), "phone"))
    @Test fun a_paused_song_not_on_the_card_doesnt_come_back() = assertFalse(pick(Side(false, 500, now - 1_000), Side(true, 100), "laptop"))
}
