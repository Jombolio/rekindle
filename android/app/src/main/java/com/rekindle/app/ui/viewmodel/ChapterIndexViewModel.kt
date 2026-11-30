package com.rekindle.app.ui.viewmodel

import kotlinx.coroutines.flow.StateFlow
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.rekindle.app.core.download.DownloadState
import com.rekindle.app.core.download.FolderDownloadState
import com.rekindle.app.core.download.FolderDownloadStatus
import com.rekindle.app.core.prefs.PrefsStore
import com.rekindle.app.data.db.ProgressQueueDao
import com.rekindle.app.data.db.ProgressQueueEntity
import com.rekindle.app.data.repository.AniListException
import com.rekindle.app.data.repository.AniListRepository
import com.rekindle.app.data.repository.DownloadRepository
import com.rekindle.app.data.repository.MediaRepository
import com.rekindle.app.data.repository.MetadataRepository
import com.rekindle.app.domain.model.AniListAccount
import com.rekindle.app.domain.model.AniListListItem
import com.rekindle.app.domain.model.AniListSeries
import com.rekindle.app.domain.model.MangaMetadata
import com.rekindle.app.domain.model.Media
import com.rekindle.app.domain.model.ProgressSummary
import com.rekindle.app.domain.model.ScrapeResult
import com.rekindle.app.domain.model.ScrapeStatus
import org.json.JSONObject
import retrofit2.HttpException
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject

data class ChapterIndexState(
    val chapters: List<Media> = emptyList(),
    val readProgress: Map<String, ProgressQueueEntity> = emptyMap(),
    /** Server reading state by media id: cross-device progress and "new" flags. */
    val summaries: Map<String, ProgressSummary> = emptyMap(),
    val loading: Boolean = true,
    val error: String? = null,
    val metadata: MangaMetadata? = null,
    val metadataLoading: Boolean = false,
    val metadataScraping: Boolean = false,
    val metadataError: String? = null,
    // Non-null while a conflict is awaiting admin resolution
    val metadataConflict: ScrapeResult? = null,
    val metadataNoChange: Boolean = false,
    /** The series on AniList; null until loaded, or when the server can't link accounts. */
    val aniList: AniListSeries? = null,
    /** Loaded while the user has no account linked, to know whether they can link one. */
    val aniListAccount: AniListAccount? = null,
    val aniListBusy: Boolean = false,
    /** A message to show once, such as why a change wasn't saved. */
    val aniListMessage: String? = null,
)

@HiltViewModel
class ChapterIndexViewModel @Inject constructor(
    savedStateHandle: SavedStateHandle,
    private val repo: MediaRepository,
    private val downloadRepo: DownloadRepository,
    private val metadataRepo: MetadataRepository,
    private val aniListRepo: AniListRepository,
    private val progressDao: ProgressQueueDao,
    private val prefs: PrefsStore,
) : ViewModel() {

    /** Settings → Show file extensions. */
    val showFileExtensions: StateFlow<Boolean> = prefs.showFileExtensions
        .stateIn(viewModelScope, SharingStarted.Eagerly, false)

    private val folderId: String = checkNotNull(savedStateHandle["folderId"])
    val libraryType: String? = savedStateHandle["libraryType"]

    /** Manga, and light novels in book libraries, can be tracked on AniList. */
    val showsAniList: Boolean = libraryType == "manga" || libraryType == "book" || libraryType == "books"

    private val _state = MutableStateFlow(ChapterIndexState())
    val state = _state.asStateFlow()

    val downloadStates = downloadRepo.states.stateIn(
        viewModelScope,
        SharingStarted.Lazily,
        emptyMap(),
    )

    val folderDownloadState = downloadRepo.folderStates.map {
        it[folderId] ?: FolderDownloadState()
    }.stateIn(
        viewModelScope,
        SharingStarted.Eagerly,
        FolderDownloadState(),
    )

    val canDownload = prefs.permissionLevel.map { it >= 2 }.stateIn(
        viewModelScope,
        SharingStarted.Eagerly,
        false,
    )

    val isAdmin = prefs.permissionLevel.map { it >= 4 }.stateIn(
        viewModelScope,
        SharingStarted.Eagerly,
        false,
    )

    val canManageMedia = prefs.permissionLevel.map { it >= 3 }.stateIn(
        viewModelScope,
        SharingStarted.Eagerly,
        false,
    )

    var authHeader: String = ""
        private set
    private var baseUrl: String = ""

    init {
        viewModelScope.launch {
            authHeader = "Bearer ${prefs.token.first() ?: ""}"
            baseUrl = prefs.serverUrl.first()
            runCatching { repo.getChapters(folderId) }
                .onSuccess { chapters ->
                    _state.update { it.copy(chapters = chapters, loading = false) }
                    loadSummaries()
                    chapters.forEach { downloadRepo.restoreIfNeeded(it.id) }
                    downloadRepo.restoreFolderIfNeeded(folderId)
                    // Observe (not one-shot read) so the badges refresh the moment
                    // the reader writes progress — a one-shot load in init showed
                    // stale "In progress · N / M" labels after backing out of a
                    // chapter, because this ViewModel survives the navigation.
                    val ids = chapters.filter { !it.isFolder }.map { it.id }
                    launch {
                        progressDao.observeByMediaIds(ids).collect { rows ->
                            _state.update { st ->
                                st.copy(readProgress = rows.associateBy { it.mediaId })
                            }
                        }
                    }
                }
                .onFailure { e -> _state.update { it.copy(loading = false, error = e.message) } }

            // Load metadata for manga and comic libraries
            if (libraryType == "manga" || libraryType == "comic") {
                _state.update { it.copy(metadataLoading = true) }
                val meta = metadataRepo.getMetadata(folderId)
                _state.update { it.copy(metadata = meta, metadataLoading = false) }
            }
            if (showsAniList) loadAniList()
        }
        // This ViewModel survives opening the reader; refresh the server
        // summaries once it reports the exit-time sync.
        viewModelScope.launch {
            repo.coverProgressChanged.collect { loadSummaries() }
        }
    }

    private fun loadSummaries() {
        val chapters = _state.value.chapters
        if (chapters.isEmpty()) return
        viewModelScope.launch {
            val fetched = repo.getProgressSummaries(chapters)
            _state.update { it.copy(summaries = fetched) }
        }
    }

    /**
     * What to show for [media]: unsynced local progress first (it is newer than
     * anything the server has), then the server's summary, then synced local
     * progress (offline).
     */
    fun summaryFor(media: Media, state: ChapterIndexState): ProgressSummary? {
        val remote = state.summaries[media.id]
        // A read mark holds whatever the progress says, unsynced or not.
        if (remote?.markedRead == true) return remote
        val local = state.readProgress[media.id]?.let {
            ProgressSummary.fromLocal(media.id, it.currentPage, it.isCompleted, media.pageCount)
        }
        if (local != null && state.readProgress[media.id]?.synced == false) return local
        return remote ?: local
    }

    /** Leaves a chapter out of the series' progress, or counts it again, then tells the user. */
    fun setTrackingIgnored(media: Media, ignored: Boolean, onDone: (String) -> Unit) {
        viewModelScope.launch {
            onDone(repo.setTrackingIgnored(media.id, ignored))
            loadSummaries()
        }
    }

    /** Marks a chapter as read, or removes the mark, then tells the user via [onDone]. */
    fun setReadMark(media: Media, marked: Boolean, onDone: (String) -> Unit) {
        viewModelScope.launch {
            onDone(repo.setReadMark(media.id, marked, media.isFolder))
            loadSummaries()
        }
    }

    fun scrapeMetadata() {
        if (_state.value.metadataScraping) return
        viewModelScope.launch {
            _state.update { it.copy(metadataScraping = true, metadataError = null, metadataNoChange = false, metadataConflict = null) }
            runCatching { metadataRepo.scrapeMetadata(folderId) }
                .onSuccess { result ->
                    when (result.status) {
                        ScrapeStatus.CREATED ->
                            _state.update { it.copy(metadata = result.data, metadataScraping = false) }
                        ScrapeStatus.NO_CHANGE ->
                            _state.update { it.copy(metadataScraping = false, metadataNoChange = true) }
                        ScrapeStatus.CONFLICT ->
                            _state.update { it.copy(metadataScraping = false, metadataConflict = result) }
                    }
                }
                .onFailure { e -> _state.update { it.copy(metadataScraping = false, metadataError = e.friendlyMessage()) } }
        }
    }

    fun commitMetadata(metadata: MangaMetadata) {
        viewModelScope.launch {
            runCatching { metadataRepo.commitMetadata(folderId, metadata) }
                .onSuccess { saved -> _state.update { it.copy(metadata = saved, metadataConflict = null) } }
                .onFailure { e -> _state.update { it.copy(metadataError = e.message, metadataConflict = null) } }
        }
    }

    fun updateMetadata(metadata: MangaMetadata) {
        viewModelScope.launch {
            runCatching { metadataRepo.updateMetadata(folderId, metadata) }
                .onSuccess { saved -> _state.update { it.copy(metadata = saved) } }
                .onFailure { e -> _state.update { it.copy(metadataError = e.friendlyMessage()) } }
        }
    }

    // ── AniList ───────────────────────────────────────────────────────────────

    fun loadAniList() {
        viewModelScope.launch {
            val series = try {
                aniListRepo.getSeries(folderId)
            } catch (e: Exception) {
                AniListSeries(state = "unavailable", error = "Couldn't reach the server.")
            }
            // Linking (or reconnecting) needs the server's AniList address.
            val account = if (series?.state == "not_linked" || series?.state == "expired") {
                runCatching { aniListRepo.getAccount() }.getOrNull()
            } else null
            _state.update { it.copy(aniList = series, aniListAccount = account) }
        }
    }

    /** Links the pasted token. [onDone] gets null on success, or why it failed. */
    fun linkAniList(pasted: String, onDone: (String?) -> Unit) {
        viewModelScope.launch {
            _state.update { it.copy(aniListBusy = true) }
            val error = try {
                aniListRepo.link(pasted)
                null
            } catch (e: AniListException) {
                e.message
            }
            _state.update { it.copy(aniListBusy = false) }
            onDone(error)
            if (error == null) loadAniList()
        }
    }

    /** Changes the user's entry. Null fields stay as they are; [score] is 0 to 100. */
    fun saveAniListEntry(status: String?, score: Int?, progress: Int?, progressVolumes: Int?) =
        runAniList { aniListRepo.saveEntry(folderId, status, score, progress, progressVolumes) }

    fun setAniListSeriesAutoSync(autoSync: Boolean) =
        runAniList { aniListRepo.setChoices(folderId, autoSync = autoSync) }

    /** What bare numbers in file names count as: "volume", "chapter", or null for not sure. */
    fun setAniListNumberKind(kind: String?) = runAniList {
        if (kind == null) aniListRepo.setChoices(folderId, clearNumberKind = true)
        else aniListRepo.setChoices(folderId, numberKind = kind)
    }

    fun setAniListAccountAutoSync(autoSync: Boolean) {
        viewModelScope.launch {
            _state.update { it.copy(aniListBusy = true) }
            try {
                aniListRepo.setAutoSync(autoSync)
                _state.update { st -> st.copy(aniList = st.aniList?.copy(accountAutoSync = autoSync)) }
            } catch (e: AniListException) {
                _state.update { it.copy(aniListMessage = e.message) }
            }
            _state.update { it.copy(aniListBusy = false) }
        }
    }

    fun unlinkAniList() {
        viewModelScope.launch {
            _state.update { it.copy(aniListBusy = true) }
            try {
                aniListRepo.unlink()
            } catch (e: AniListException) {
                _state.update { it.copy(aniListMessage = e.message) }
            }
            _state.update { it.copy(aniListBusy = false) }
            loadAniList()
        }
    }

    fun dismissAniListMessage() = _state.update { it.copy(aniListMessage = null) }

    /** AniList series named like [query], for the match dialog: light novels in a book library. */
    fun searchAniList(query: String, onResult: (List<AniListListItem>?, String?) -> Unit) {
        val novels = _state.value.aniList?.isBooks ?: (libraryType == "book" || libraryType == "books")
        viewModelScope.launch {
            try {
                onResult(aniListRepo.search(query, novels), null)
            } catch (e: AniListException) {
                onResult(null, e.message)
            }
        }
    }

    /** Matches the folder to the AniList series the user confirmed. [onDone] gets an error, or null. */
    fun matchAniList(anilistId: Int, onDone: (String?) -> Unit) {
        val seriesId = _state.value.aniList?.seriesId ?: folderId
        viewModelScope.launch {
            try {
                val result = aniListRepo.setMatch(seriesId, anilistId)
                _state.update { it.copy(aniList = result) }
                onDone(null)
            } catch (e: AniListException) {
                onDone(e.message)
            }
        }
    }

    fun clearAniListMatch() {
        val seriesId = _state.value.aniList?.seriesId ?: folderId
        runAniList { aniListRepo.clearMatch(seriesId) }
    }

    /** After an import marked files read: show the new marks. */
    fun reloadAfterImport(marked: Int) {
        _state.update {
            it.copy(
                aniListMessage = if (marked == 0) "Everything picked was already read."
                else "Marked $marked ${if (marked == 1) "file" else "files"} as read.",
            )
        }
        loadSummaries()
        loadAniList()
    }

    private fun runAniList(call: suspend () -> AniListSeries) {
        if (_state.value.aniListBusy) return
        viewModelScope.launch {
            _state.update { it.copy(aniListBusy = true) }
            try {
                val result = call()
                _state.update { it.copy(aniList = result) }
            } catch (e: AniListException) {
                _state.update { it.copy(aniListMessage = e.message) }
                if (e.code == "expired") loadAniList()
            }
            _state.update { it.copy(aniListBusy = false) }
        }
    }

    fun dismissConflict() = _state.update { it.copy(metadataConflict = null) }
    fun dismissNoChange() = _state.update { it.copy(metadataNoChange = false) }
    fun dismissMetadataError() = _state.update { it.copy(metadataError = null) }

    fun downloadStateFor(mediaId: String): DownloadState = downloadRepo.stateFor(mediaId)
    fun download(media: Media) {
        // Manga reads right-to-left; persist that now so it's correct when opened
        // offline (the reader can't infer direction without the server).
        if (libraryType == "manga") viewModelScope.launch { prefs.setRtl(media.id, true) }
        downloadRepo.download(media.id, media.format, media.displayTitle, media.relativePath)
    }
    fun deleteDownload(mediaId: String) = downloadRepo.delete(mediaId)
    fun cancelDownload(mediaId: String) = downloadRepo.cancel(mediaId)
    fun coverUrl(mediaId: String) = repo.coverUrl(baseUrl, mediaId)

    // ── Folder (bulk) download ────────────────────────────────────────────────

    fun downloadFolder() {
        val status = folderDownloadState.value.status
        if (status == FolderDownloadStatus.FETCHING || status == FolderDownloadStatus.DOWNLOADING) return

        viewModelScope.launch {
            downloadRepo.setFolderState(folderId, FolderDownloadState(FolderDownloadStatus.FETCHING))

            val folderArchiveIds = ConcurrentHashMap<String, Set<String>>()
            val archives = runCatching { repo.collectLeafArchives(folderId, folderArchiveIds) }
                .getOrElse { e ->
                    downloadRepo.setFolderState(
                        folderId,
                        FolderDownloadState(FolderDownloadStatus.FAILED, error = e.message),
                    )
                    return@launch
                }

            if (libraryType == "manga") prefs.setRtlForAll(archives.map { it.id }, true)
            downloadRepo.downloadFolderArchives(folderId, archives, folderArchiveIds)
        }
    }

    fun cancelFolderDownload() = downloadRepo.cancelFolderDownload(folderId)

    private fun Throwable.friendlyMessage(): String {
        if (this is HttpException) {
            val body = runCatching { response()?.errorBody()?.string() }.getOrNull()
            val serverMsg = body?.let { runCatching { JSONObject(it).optString("error") }.getOrNull() }
            if (!serverMsg.isNullOrBlank()) return serverMsg
            return when (code()) {
                422  -> "No API key configured for this library type."
                404  -> "No metadata found for this title."
                else -> "Server error ${code()}."
            }
        }
        return message ?: "Unknown error."
    }

}
