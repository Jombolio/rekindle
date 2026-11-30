package com.rekindle.app.domain.model

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AniListImportLabelsTest {
    @Test
    fun kindsHaveReadersNames() {
        assertEquals("Light novel", aniListKindLabel("light_novel"))
        assertEquals("Manhwa", aniListKindLabel("manhwa"))
        assertEquals("Manhua", aniListKindLabel("manhua"))
        assertEquals("One-shot", aniListKindLabel("one_shot"))
        assertEquals("Manga", aniListKindLabel(null))
    }

    @Test
    fun anEntryShowsItsStatusAndProgress() {
        val novel = AniListMediaInfo(id = 1, title = "Overlord", volumes = 16, kind = "light_novel")
        assertEquals(
            "Light novel · Reading · Vol 3 / 16",
            describeAniList(novel, AniListEntry(status = "CURRENT", score = 0, progress = 0, progressVolumes = 3)),
        )
    }

    @Test
    fun aSearchResultShowsItsLength() {
        val manhwa = AniListMediaInfo(id = 2, title = "Solo Leveling", chapters = 200, status = "FINISHED", kind = "manhwa")
        assertEquals("Manhwa · 200 chapters", describeAniList(manhwa, null))
    }

    @Test
    fun aBookSeriesKnowsItIsOne() {
        assertTrue(AniListSeries(state = "no_match", libraryType = "book").isBooks)
        assertFalse(AniListSeries(state = "ok", libraryType = "manga", matchedBy = "metadata").isConfirmedMatch)
        assertTrue(AniListSeries(state = "ok", matchedBy = "confirmed").isConfirmedMatch)
    }
}
