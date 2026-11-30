package com.rekindle.app.domain.model

import kotlin.math.roundToInt

/** The signed-in user's AniList account on the active server. */
data class AniListAccount(
    /** The server has an AniList client id, so accounts can be linked. */
    val available: Boolean,
    val authorizeUrl: String?,
    val linked: Boolean,
    val name: String?,
    val scoreFormat: String?,
    val expired: Boolean,
    val autoSync: Boolean,
)

/** The user's AniList list entry for a series. [score] is 0 to 100; 0 is none. */
data class AniListEntry(
    val status: String,
    val score: Int,
    val progress: Int,
    val progressVolumes: Int,
)

/** What the series screen shows about a series on AniList. */
data class AniListSeries(
    /** "ok", "not_linked", "expired", "not_manga", "no_match" or "unavailable". */
    val state: String,
    val error: String? = null,
    /** The folder, its own name, and its library's type ("manga" or "book"). */
    val seriesId: String? = null,
    val seriesTitle: String? = null,
    val libraryType: String? = null,
    /** "confirmed" when the user matched the folder themselves, else "metadata". */
    val matchedBy: String? = null,
    /** "manga", "manhwa", "manhua", "one_shot" or "light_novel". */
    val kind: String? = null,
    val title: String? = null,
    val siteUrl: String? = null,
    val totalChapters: Int? = null,
    val totalVolumes: Int? = null,
    val entry: AniListEntry? = null,
    val scoreFormat: String? = null,
    /** What the user has finished in Rekindle, as AniList counts it. */
    val readChapters: Int? = null,
    val readVolumes: Int? = null,
    /** Some file names only have a number, and the user hasn't said what it is. */
    val hasBareNumbers: Boolean = false,
    /** The account-wide switch for updating AniList from reading. */
    val accountAutoSync: Boolean = false,
    /** The user's choice for this series; null until they make one. */
    val autoSync: Boolean? = null,
    /** "volume" or "chapter": what bare numbers in file names count as. */
    val numberKind: String? = null,
) {
    /**
     * Whether reading this series updates AniList: the user's choice, or, until
     * they make one, whether it's already on their list.
     */
    val syncsAutomatically: Boolean get() = accountAutoSync && (autoSync ?: (entry != null))

    val isBooks: Boolean get() = libraryType == "book" || libraryType == "books"

    val isConfirmedMatch: Boolean get() = matchedBy == "confirmed"
}

/** A series on AniList: manga, manhwa, manhua, a one-shot or a light novel. */
data class AniListMediaInfo(
    val id: Int,
    val title: String,
    val siteUrl: String? = null,
    val coverUrl: String? = null,
    val chapters: Int? = null,
    val volumes: Int? = null,
    /** AniList's publishing status, such as "RELEASING" or "FINISHED". */
    val status: String? = null,
    val kind: String = "manga",
)

/** An AniList series with the user's entry for it, if they have one. */
data class AniListListItem(val media: AniListMediaInfo, val entry: AniListEntry?)

/** A library folder and the entry on the user's AniList list it is. */
data class AniListImportRow(
    val seriesId: String,
    val seriesTitle: String,
    val libraryName: String,
    val libraryType: String,
    /** "confirmed", "metadata" or, not confirmed yet, "suggested". */
    val matchedBy: String,
    val media: AniListMediaInfo,
    val entry: AniListEntry,
    /** Tracked files in the folder, and how many are finished. */
    val archives: Int,
    val finished: Int,
    /** Files importing would mark as read. */
    val toMark: Int,
)

/** What importing the user's AniList list would do. */
data class AniListImportPlan(
    /** "ok", "not_linked", "expired" or "unavailable". */
    val state: String,
    val error: String? = null,
    val matched: List<AniListImportRow> = emptyList(),
    val suggested: List<AniListImportRow> = emptyList(),
    val notInLibrary: List<AniListListItem> = emptyList(),
)

/** What readers call a kind of series. */
fun aniListKindLabel(kind: String?): String = when (kind) {
    "light_novel" -> "Light novel"
    "one_shot" -> "One-shot"
    "manhwa" -> "Manhwa"
    "manhua" -> "Manhua"
    else -> "Manga"
}

/** "Light novel · Reading · Vol 3 / 16". */
fun describeAniList(media: AniListMediaInfo, entry: AniListEntry?): String {
    val parts = mutableListOf(aniListKindLabel(media.kind))
    if (entry != null) {
        parts += aniListStatusLabel(entry.status)
        if (entry.progress > 0) parts += media.chapters?.let { "Ch ${entry.progress} / $it" } ?: "Ch ${entry.progress}"
        if (entry.progressVolumes > 0) {
            parts += media.volumes?.let { "Vol ${entry.progressVolumes} / $it" } ?: "Vol ${entry.progressVolumes}"
        }
    } else {
        media.volumes?.let { parts += "$it ${if (it == 1) "volume" else "volumes"}" }
        media.chapters?.let { parts += "$it ${if (it == 1) "chapter" else "chapters"}" }
        if (media.status == "RELEASING") parts += "Ongoing"
    }
    return parts.joinToString(" · ")
}

/** AniList list statuses in AniList's order, with Rekindle's names for them. */
val aniListStatuses = listOf(
    "CURRENT" to "Reading",
    "PLANNING" to "Planning",
    "COMPLETED" to "Completed",
    "REPEATING" to "Rereading",
    "PAUSED" to "Paused",
    "DROPPED" to "Dropped",
)

fun aniListStatusLabel(status: String): String =
    aniListStatuses.firstOrNull { it.first == status }?.second ?: status

/** Scores in the user's own AniList format. AniList stores them 0 to 100. */
object AniListScore {
    /** The highest score in [format], and the step between scores. */
    fun range(format: String?): Pair<Float, Float> = when (format) {
        "POINT_100" -> 100f to 1f
        "POINT_10_DECIMAL" -> 10f to 0.5f
        "POINT_5" -> 5f to 1f
        "POINT_3" -> 3f to 1f
        else -> 10f to 1f // POINT_10
    }

    fun fromRaw(raw: Int, format: String?): Float = when (format) {
        "POINT_100" -> raw.toFloat()
        "POINT_10_DECIMAL" -> (raw / 5f).roundToInt() / 2f // nearest half
        "POINT_5" -> (raw / 20f).roundToInt().toFloat()
        "POINT_3" -> when {
            raw == 0 -> 0f
            raw <= 35 -> 1f
            raw <= 60 -> 2f
            else -> 3f
        }
        else -> (raw / 10f).roundToInt().toFloat()
    }

    fun toRaw(value: Float, format: String?): Int = when (format) {
        "POINT_100" -> value.roundToInt()
        "POINT_5" -> (value * 20).roundToInt()
        "POINT_3" -> intArrayOf(0, 35, 60, 85)[value.roundToInt().coerceIn(0, 3)]
        else -> (value * 10).roundToInt()
    }.coerceIn(0, 100)

    fun label(value: Float, format: String?): String {
        if (value == 0f) return "No score"
        return when (format) {
            "POINT_3" -> arrayOf("", "☹", "😐", "☺")[value.roundToInt().coerceIn(0, 3)]
            "POINT_5" -> "★".repeat(value.roundToInt())
            "POINT_10_DECIMAL" -> "%.1f".format(value)
            "POINT_100" -> "${value.roundToInt()} / 100"
            else -> "${value.roundToInt()} / 10"
        }
    }
}
