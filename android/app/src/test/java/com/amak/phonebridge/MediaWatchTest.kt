package com.amak.phonebridge

import android.media.session.PlaybackState
import com.amak.phonebridge.MediaPick.Seen
import org.junit.Assert.assertEquals
import org.junit.Test

class MediaWatchTest {
    private val none = PlaybackState.STATE_NONE
    private val paused = PlaybackState.STATE_PAUSED
    private val playing = PlaybackState.STATE_PLAYING
    private val spotify = Seen("spotify", paused, true)

    @Test fun aShortOverPausedMusic() =
        assertEquals(1 to true, MediaPick.best(listOf(spotify, Seen("youtube", none, false)), "youtube", true))

    @Test fun theShortEnded() =
        assertEquals(0 to false, MediaPick.best(listOf(spotify, Seen("youtube", none, false)), "youtube", false))

    @Test fun playingWinsOverOrder() =
        assertEquals(1 to false, MediaPick.best(listOf(spotify, Seen("youtube", playing, true)), "spotify", true))

    @Test fun theLastPausedOne() =
        assertEquals(1 to false, MediaPick.best(listOf(spotify, Seen("podcasts", paused, true)), "podcasts", false))

    @Test fun otherSoundsLeavePausedMusic() = // a voice note, say
        assertEquals(0 to false, MediaPick.best(listOf(spotify, Seen("youtube", none, false)), "spotify", true))

    @Test fun nothing() = assertEquals(-1 to false, MediaPick.best(emptyList(), "", false))
}
