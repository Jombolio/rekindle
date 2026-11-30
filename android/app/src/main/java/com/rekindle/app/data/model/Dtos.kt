package com.rekindle.app.data.model

import com.google.gson.annotations.SerializedName
import com.rekindle.app.domain.model.Library
import com.rekindle.app.domain.model.Media
import com.rekindle.app.domain.model.PagedResponse
import com.rekindle.app.domain.model.ProgressSummary
import com.rekindle.app.domain.model.ReadingProgress

data class LibraryDto(
    val id: String,
    val name: String,
    @SerializedName("rootPath") val path: String,
    val type: String = "comic",
)

data class MediaDto(
    val id: String,
    val title: String,
    val sortTitle: String? = null,
    val format: String,
    @SerializedName("mediaType") val mediaType: String = "archive",
    @SerializedName("relativePath") val relativePath: String = "",
    @SerializedName("parentId") val parentId: String? = null,
    val pageCount: Int? = null,
    val libraryId: String,
    // Server-assigned cover cache path; changes when the archive is replaced.
    val coverCachePath: String? = null,
)

data class ReadingProgressDto(
    val mediaId: String? = null,
    val currentPage: Int = 0,
    val isCompleted: Boolean = false,
    val lastReadAt: String? = null,
    val positionFraction: Double? = null,
)

data class BookChapterDto(val title: String = "", val path: String = "")

data class BookManifestDto(
    val title: String = "",
    val chapters: List<BookChapterDto> = emptyList(),
)

data class ProgressSummaryRequest(val ids: List<String>)

data class ProgressSummaryDto(
    val mediaId: String,
    val progress: Double = 0.0,
    val isCompleted: Boolean = false,
    val newCount: Int = 0,
    val isNew: Boolean = false,
    val markedRead: Boolean = false,
    val ignored: Boolean = false,
)

data class PagedResponseDto<T>(
    val items: List<T>,
    val total: Int,
    val page: Int,
    val pageSize: Int,
    val totalPages: Int,
)

data class PageCountDto(
    val pageCount: Int,
    val spreads: List<Boolean> = emptyList(),
)

data class LoginRequest(val username: String, val password: String)
data class LoginResponse(val token: String, val permissionLevel: Int = 2)
data class SetupRequest(val username: String, val password: String, val setupToken: String)

/** [lastReadAt] is the client-side write time (ISO-8601 UTC). The server uses it
 *  to order offline-queued writes correctly; without it a stale flush is stamped
 *  with its arrival time and wins over newer progress from another device. */
data class SaveProgressRequest(
    val currentPage: Int,
    val isCompleted: Boolean,
    val lastReadAt: String? = null,
    val positionFraction: Double? = null,
)

data class CreateLibraryRequest(val name: String, val rootPath: String, val type: String)
data class UpdateLibraryRequest(val name: String, val rootPath: String, val type: String)

// Mappers
fun LibraryDto.toDomain() = Library(id, name, path, type)
fun MediaDto.toDomain() = Media(
    id, title, sortTitle ?: title, format, mediaType, relativePath, parentId, pageCount,
    libraryId, coverCachePath,
)
fun ReadingProgressDto.toDomain() = ReadingProgress(
    mediaId = mediaId ?: "",
    currentPage = currentPage,
    isCompleted = isCompleted,
    lastReadAt = 0L,
    positionFraction = positionFraction,
)
fun ProgressSummaryDto.toDomain() = ProgressSummary(
    mediaId = mediaId,
    progress = progress.toFloat().coerceIn(0f, 1f),
    isCompleted = isCompleted,
    newCount = newCount,
    isNew = isNew,
    markedRead = markedRead,
    ignored = ignored,
)
fun <T, R> PagedResponseDto<T>.toDomain(mapper: (T) -> R) = PagedResponse(
    items = items.map(mapper),
    total = total,
    page = page,
    pageSize = pageSize,
    totalPages = totalPages,
)

// ── Admin ─────────────────────────────────────────────────────────────────

data class AdminUserDto(
    val id: String,
    val username: String,
    val permissionLevel: Int,
    val createdAt: String,
)

data class ScanScheduleDto(
    val libraryId: String,
    val libraryName: String = "",
    val intervalHours: Int = 0,
    val lastRunAt: String? = null,
    val nextRunAt: String? = null,
)

data class SetScanScheduleRequest(val intervalHours: Int)

data class AdminStatsDto(
    val userCount: Int,
    val libraryCount: Int,
    val mediaCount: Int,
    val cacheSizeBytes: Long,
)

data class ScanProgressDto(
    val phase: String = "idle",
    val filesTotal: Int = 0,
    val filesProcessed: Int = 0,
    val added: Int = 0,
    val removed: Int = 0,
    val folders: Int = 0,
    val coversQueued: Int = 0,
    val coversGenerated: Int = 0,
)

data class CreateUserRequest(val username: String, val password: String, val permissionLevel: Int = 2)
data class UpdatePermissionRequest(val permissionLevel: Int)
data class UpdatePasswordRequest(val password: String)
data class UploadResponseDto(val message: String, val fileName: String? = null)
data class ClearCacheResponseDto(val message: String, val freedBytes: Long = 0)

fun AdminUserDto.toDomain() = com.rekindle.app.domain.model.AdminUser(id, username, permissionLevel, createdAt)
fun AdminStatsDto.toDomain() = com.rekindle.app.domain.model.AdminStats(userCount, libraryCount, mediaCount, cacheSizeBytes)

// ── Metadata ──────────────────────────────────────────────────────────────

data class MangaMetadataDto(
    val mediaId: String,
    val title: String? = null,
    val synopsis: String? = null,
    val genres: String? = null,
    val score: Double? = null,
    val status: String? = null,
    val year: Int? = null,
    val malId: Int? = null,
    val anilistId: Int? = null,
    val comicvineId: Int? = null,
    val source: String? = null,
    val lastScrapedAt: String? = null,
)

data class MetadataConfigDto(
    val malClientIdSet: Boolean = false,
    val comicvineApiKeySet: Boolean = false,
    val anilistClientIdSet: Boolean? = null,
    val anilistAvailable: Boolean? = null,
)
data class SetMetadataConfigRequest(
    val malClientId: String?,
    val comicvineApiKey: String? = null,
    val anilistClientId: String? = null,
)

fun com.rekindle.app.domain.model.MangaMetadata.toDto() = MangaMetadataDto(
    mediaId, title, synopsis, genres, score, status, year, malId, anilistId, comicvineId, source, lastScrapedAt,
)

fun MangaMetadataDto.toDomain() = com.rekindle.app.domain.model.MangaMetadata(
    mediaId, title, synopsis, genres, score, status, year, malId, anilistId, comicvineId, source, lastScrapedAt,
)
fun MetadataConfigDto.toDomain() = com.rekindle.app.domain.model.MetadataConfig(
    malClientIdSet, comicvineApiKeySet, anilistClientIdSet == true, anilistAvailable == true,
)

data class ScrapeResultDto(
    val status: String,
    val data: MangaMetadataDto,
    val existing: MangaMetadataDto? = null,
)

fun ScrapeResultDto.toDomain(): com.rekindle.app.domain.model.ScrapeResult {
    // The server emits Status.ToString().ToLowerInvariant(), i.e. "nochange"
    // (no underscore); "no_change" is tolerated in case that ever changes.
    val status = when (this.status) {
        "nochange", "no_change" -> com.rekindle.app.domain.model.ScrapeStatus.NO_CHANGE
        "conflict"              -> com.rekindle.app.domain.model.ScrapeStatus.CONFLICT
        else                    -> com.rekindle.app.domain.model.ScrapeStatus.CREATED
    }
    return com.rekindle.app.domain.model.ScrapeResult(
        status   = status,
        data     = data.toDomain(),
        existing = existing?.toDomain(),
    )
}

// ── AniList ───────────────────────────────────────────────────────────────
// Gson fills these without Kotlin's defaults, so every field may be null.

data class AniListAccountDto(
    val available: Boolean? = null,
    val authorizeUrl: String? = null,
    val linked: Boolean? = null,
    val name: String? = null,
    val avatarUrl: String? = null,
    val scoreFormat: String? = null,
    val expired: Boolean? = null,
    val autoSync: Boolean? = null,
)

data class AniListMediaDto(
    val id: Int? = null,
    val title: String? = null,
    val siteUrl: String? = null,
    val coverUrl: String? = null,
    val chapters: Int? = null,
    val volumes: Int? = null,
    val status: String? = null,
    val kind: String? = null,
)

data class AniListEntryDto(
    val status: String? = null,
    val score: Int? = null,
    val progress: Int? = null,
    val progressVolumes: Int? = null,
)

data class AniListLocalDto(
    val chapters: Int? = null,
    val volumes: Int? = null,
    val hasBareNumbers: Boolean? = null,
)

data class AniListSeriesDto(
    val state: String? = null,
    val error: String? = null,
    val seriesId: String? = null,
    val seriesTitle: String? = null,
    val libraryType: String? = null,
    val matchedBy: String? = null,
    val anilist: AniListMediaDto? = null,
    val entry: AniListEntryDto? = null,
    val scoreFormat: String? = null,
    val local: AniListLocalDto? = null,
    val accountAutoSync: Boolean? = null,
    val autoSync: Boolean? = null,
    val numberKind: String? = null,
)

/** Null fields are left out of the request, and so stay as they are. */
data class AniListEntryRequest(
    val status: String? = null,
    val score: Int? = null,
    val progress: Int? = null,
    val progressVolumes: Int? = null,
)

data class AniListChoicesRequest(
    val autoSync: Boolean? = null,
    val numberKind: String? = null,
    val clearNumberKind: Boolean? = null,
)

data class AniListLinkRequest(val token: String)
data class AniListAutoSyncRequest(val autoSync: Boolean)
data class AniListMatchRequest(val anilistId: Int)
data class AniListImportApplyRequest(val seriesIds: List<String>)
data class AniListRejectRequest(val seriesId: String, val anilistId: Int)

data class AniListListItemDto(
    val anilist: AniListMediaDto? = null,
    val entry: AniListEntryDto? = null,
)

data class AniListSearchDto(val results: List<AniListListItemDto>? = null)

data class AniListImportRowDto(
    val seriesId: String? = null,
    val seriesTitle: String? = null,
    val path: String? = null,
    val libraryName: String? = null,
    val libraryType: String? = null,
    val matchedBy: String? = null,
    val anilist: AniListMediaDto? = null,
    val entry: AniListEntryDto? = null,
    val local: AniListLocalDto? = null,
    val archives: Int? = null,
    val finished: Int? = null,
    val toMark: Int? = null,
)

data class AniListImportPlanDto(
    val state: String? = null,
    val error: String? = null,
    val scoreFormat: String? = null,
    val matched: List<AniListImportRowDto>? = null,
    val suggested: List<AniListImportRowDto>? = null,
    val notInLibrary: List<AniListListItemDto>? = null,
)

data class AniListImportAppliedDto(val series: Int? = null, val marked: Int? = null)

fun AniListMediaDto.toDomain() = com.rekindle.app.domain.model.AniListMediaInfo(
    id = id ?: 0,
    title = title.orEmpty(),
    siteUrl = siteUrl,
    coverUrl = coverUrl,
    chapters = chapters,
    volumes = volumes,
    status = status,
    kind = kind ?: "manga",
)

fun AniListEntryDto.toDomain() = com.rekindle.app.domain.model.AniListEntry(
    status = status ?: "CURRENT",
    score = score ?: 0,
    progress = progress ?: 0,
    progressVolumes = progressVolumes ?: 0,
)

fun AniListListItemDto.toDomain() = com.rekindle.app.domain.model.AniListListItem(
    media = (anilist ?: AniListMediaDto()).toDomain(),
    entry = entry?.toDomain(),
)

fun AniListImportRowDto.toDomain() = com.rekindle.app.domain.model.AniListImportRow(
    seriesId = seriesId.orEmpty(),
    seriesTitle = seriesTitle.orEmpty(),
    libraryName = libraryName.orEmpty(),
    libraryType = libraryType.orEmpty(),
    matchedBy = matchedBy ?: "metadata",
    media = (anilist ?: AniListMediaDto()).toDomain(),
    entry = (entry ?: AniListEntryDto()).toDomain(),
    archives = archives ?: 0,
    finished = finished ?: 0,
    toMark = toMark ?: 0,
)

fun AniListImportPlanDto.toDomain() = com.rekindle.app.domain.model.AniListImportPlan(
    state = state ?: "unavailable",
    error = error,
    matched = matched.orEmpty().map { it.toDomain() },
    suggested = suggested.orEmpty().map { it.toDomain() },
    notInLibrary = notInLibrary.orEmpty().map { it.toDomain() },
)

fun AniListAccountDto.toDomain() = com.rekindle.app.domain.model.AniListAccount(
    available = available == true,
    authorizeUrl = authorizeUrl,
    linked = linked == true,
    name = name,
    scoreFormat = scoreFormat,
    expired = expired == true,
    autoSync = autoSync == true,
)

fun AniListSeriesDto.toDomain() = com.rekindle.app.domain.model.AniListSeries(
    state = state ?: "unavailable",
    error = error,
    seriesId = seriesId,
    seriesTitle = seriesTitle,
    libraryType = libraryType,
    matchedBy = matchedBy,
    kind = anilist?.kind,
    title = anilist?.title,
    siteUrl = anilist?.siteUrl,
    totalChapters = anilist?.chapters,
    totalVolumes = anilist?.volumes,
    entry = entry?.let {
        com.rekindle.app.domain.model.AniListEntry(
            status = it.status ?: "CURRENT",
            score = it.score ?: 0,
            progress = it.progress ?: 0,
            progressVolumes = it.progressVolumes ?: 0,
        )
    },
    scoreFormat = scoreFormat,
    readChapters = local?.chapters,
    readVolumes = local?.volumes,
    hasBareNumbers = local?.hasBareNumbers == true,
    accountAutoSync = accountAutoSync == true,
    autoSync = autoSync,
    numberKind = numberKind,
)
