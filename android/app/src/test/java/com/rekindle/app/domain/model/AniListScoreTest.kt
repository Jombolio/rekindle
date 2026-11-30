package com.rekindle.app.domain.model

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AniListScoreTest {
    @Test
    fun `each format round-trips through AniList's 0 to 100`() {
        val cases = mapOf(
            "POINT_100" to listOf(0f, 1f, 73f, 100f),
            "POINT_10_DECIMAL" to listOf(0f, 0.5f, 7.5f, 10f),
            "POINT_10" to listOf(0f, 1f, 8f, 10f),
            "POINT_5" to listOf(0f, 1f, 4f, 5f),
            "POINT_3" to listOf(0f, 1f, 2f, 3f),
        )
        for ((format, values) in cases) {
            for (v in values) {
                val raw = AniListScore.toRaw(v, format)
                assertTrue("$format $v", raw in 0..100)
                assertEquals("$format $v", v, AniListScore.fromRaw(raw, format))
            }
        }
    }

    @Test
    fun `a score set elsewhere shows at the nearest step`() {
        assertEquals(9f, AniListScore.fromRaw(87, "POINT_10"))
        assertEquals(8.5f, AniListScore.fromRaw(87, "POINT_10_DECIMAL"))
        assertEquals(4f, AniListScore.fromRaw(87, "POINT_5"))
        assertEquals(2f, AniListScore.fromRaw(40, "POINT_3"))
    }

    @Test
    fun `a series syncs once chosen, or while it is on the list`() {
        val entry = AniListEntry("CURRENT", 0, 0, 0)
        assertTrue(AniListSeries("ok", accountAutoSync = true, entry = entry).syncsAutomatically)
        assertFalse(AniListSeries("ok", accountAutoSync = true).syncsAutomatically)
        assertTrue(AniListSeries("ok", accountAutoSync = true, autoSync = true).syncsAutomatically)
        assertFalse(AniListSeries("ok", accountAutoSync = false, autoSync = true).syncsAutomatically)
    }
}
