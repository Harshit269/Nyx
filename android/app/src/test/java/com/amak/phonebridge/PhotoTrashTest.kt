package com.amak.phonebridge

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertNull
import org.junit.Test

class PhotoTrashTest {
    @Test fun numbersAreRead() = assertArrayEquals(longArrayOf(12, 345), PhotoTrash.parse(listOf("12", "345")))

    @Test fun repeatsCountOnce() = assertArrayEquals(longArrayOf(7), PhotoTrash.parse(listOf("7", "7")))

    @Test fun oneBadIdRefusesTheLot() {
        for (bad in listOf("", "-1", "1a", "../2", "1 ", "99999999999999999999", "9999999999999999999"))
            assertNull(bad, PhotoTrash.parse(listOf("5", bad)))
    }

    @Test fun nothingOrTooManyIsRefused() {
        assertNull(PhotoTrash.parse(emptyList()))
        assertNull(PhotoTrash.parse((1..PhotoTrash.MAX + 1).map { it.toString() }))
    }
}
