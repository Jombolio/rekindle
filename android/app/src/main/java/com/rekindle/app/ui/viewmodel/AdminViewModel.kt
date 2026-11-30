package com.rekindle.app.ui.viewmodel

import android.content.Context
import android.net.Uri
import android.provider.OpenableColumns
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.rekindle.app.core.prefs.PrefsStore
import com.rekindle.app.data.api.RekindleApi
import com.rekindle.app.data.repository.MetadataRepository
import com.rekindle.app.data.model.CreateUserRequest
import com.rekindle.app.data.model.MediaDto
import com.rekindle.app.data.model.ScanScheduleDto
import com.rekindle.app.data.model.SetScanScheduleRequest
import com.rekindle.app.data.model.UpdatePasswordRequest
import com.rekindle.app.data.model.UpdatePermissionRequest
import com.rekindle.app.data.model.toDomain
import com.rekindle.app.domain.model.AdminStats
import com.rekindle.app.domain.model.AdminUser
import com.rekindle.app.domain.model.Media
import com.rekindle.app.domain.model.ScanSchedule
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okio.BufferedSink
import okio.source
import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.TimeUnit
import javax.inject.Inject

data class AdminScreenState(
    val users: List<AdminUser> = emptyList(),
    val usersLoading: Boolean = false,
    val usersError: String? = null,
    val stats: AdminStats? = null,
    val statsLoading: Boolean = false,
    val statsError: String? = null,
    val clearingCache: Boolean = false,
    val uploadLoading: Boolean = false,
    val uploadError: String? = null,
    val uploadSuccess: String? = null,
    val uploadFolders: List<Media> = emptyList(),
    // Metadata / APIs tab
    val malKeySet: Boolean = false,
    val cvKeySet: Boolean = false,
    val anilistClientIdSet: Boolean = false,
    /** Users can link AniList accounts: a client id is set, or built in. */
    val anilistAvailable: Boolean = false,
    val apisLoading: Boolean = false,
    val apisSaving: Boolean = false,
    val apisError: String? = null,
    val apisSaveSuccess: Boolean = false,
    // Scheduled scans tab
    val scanSchedules: List<ScanSchedule> = emptyList(),
    val schedulesLoading: Boolean = false,
    val schedulesError: String? = null,
    /** Libraries whose schedule is being saved. */
    val schedulesSaving: Set<String> = emptySet(),
)

@HiltViewModel
class AdminViewModel @Inject constructor(
    private val api: RekindleApi,
    private val metadataRepo: MetadataRepository,
    private val prefs: PrefsStore,
    @ApplicationContext private val context: Context,
) : ViewModel() {

    // Separate upload client with generous timeouts — the shared OkHttpClient
    // has 2-minute timeouts suited to normal API calls, but a large archive
    // can take many minutes to upload over a slow connection.
    private val uploadClient = OkHttpClient.Builder()
        .connectTimeout(30, TimeUnit.SECONDS)
        .writeTimeout(30, TimeUnit.MINUTES)
        .readTimeout(5, TimeUnit.MINUTES)
        .build()

    private val _state = MutableStateFlow(AdminScreenState())
    val state = _state.asStateFlow()

    private val _cacheCleared = MutableSharedFlow<Long>(extraBufferCapacity = 1)
    val cacheCleared = _cacheCleared.asSharedFlow()

    val coverBaseUrl = prefs.serverUrl
        .map { it.trimEnd('/') }
        .stateIn(viewModelScope, SharingStarted.Eagerly, "")

    val authHeader = prefs.token
        .map { "Bearer ${it ?: ""}" }
        .stateIn(viewModelScope, SharingStarted.Eagerly, "Bearer ")

    // ── Users ─────────────────────────────────────────────────────────────────

    fun loadUsers() {
        viewModelScope.launch {
            _state.update { it.copy(usersLoading = true, usersError = null) }
            runCatching { api.getUsers().map { it.toDomain() } }
                .onSuccess { users -> _state.update { it.copy(users = users, usersLoading = false) } }
                .onFailure { e -> _state.update { it.copy(usersLoading = false, usersError = e.message) } }
        }
    }

    fun createUser(username: String, password: String, permissionLevel: Int) {
        viewModelScope.launch {
            runCatching { api.createUser(CreateUserRequest(username, password, permissionLevel)) }
                .onSuccess { loadUsers() }
                .onFailure { e -> _state.update { it.copy(usersError = e.message) } }
        }
    }

    fun updatePermission(userId: String, level: Int) {
        viewModelScope.launch {
            runCatching { api.updateUserPermission(userId, UpdatePermissionRequest(level)) }
                .onSuccess { loadUsers() }
                .onFailure { e -> _state.update { it.copy(usersError = e.message) } }
        }
    }

    fun updatePassword(userId: String, password: String) {
        viewModelScope.launch {
            runCatching { api.updateUserPassword(userId, UpdatePasswordRequest(password)) }
                .onFailure { e -> _state.update { it.copy(usersError = e.message) } }
        }
    }

    fun deleteUser(userId: String) {
        viewModelScope.launch {
            runCatching { api.deleteUser(userId) }
                .onSuccess { loadUsers() }
                .onFailure { e -> _state.update { it.copy(usersError = e.message) } }
        }
    }

    // ── Scheduled scans ───────────────────────────────────────────────────────

    fun loadScanSchedules() {
        viewModelScope.launch {
            _state.update { it.copy(schedulesLoading = true, schedulesError = null) }
            runCatching { api.getScanSchedules().map { it.toScanSchedule() } }
                .onSuccess { list -> _state.update { it.copy(scanSchedules = list, schedulesLoading = false) } }
                .onFailure { e -> _state.update { it.copy(schedulesLoading = false, schedulesError = describeScheduleError(e)) } }
        }
    }

    /** Scans [libraryId] every [intervalHours]; 0 turns scheduled scans off. */
    fun setScanSchedule(libraryId: String, intervalHours: Int) {
        viewModelScope.launch {
            _state.update { it.copy(schedulesSaving = it.schedulesSaving + libraryId) }
            runCatching { api.setScanSchedule(libraryId, SetScanScheduleRequest(intervalHours)).toScanSchedule() }
                .onSuccess { saved ->
                    _state.update { s ->
                        s.copy(scanSchedules = s.scanSchedules.map { if (it.libraryId == libraryId) saved else it })
                    }
                }
                .onFailure { e -> _state.update { it.copy(schedulesError = describeScheduleError(e)) } }
            _state.update { it.copy(schedulesSaving = it.schedulesSaving - libraryId) }
        }
    }

    private fun describeScheduleError(e: Throwable): String = when {
        e is retrofit2.HttpException && e.code() == 404 -> "Your server needs updating to schedule scans."
        e is retrofit2.HttpException -> runCatching {
            JSONObject(e.response()?.errorBody()?.string().orEmpty()).getString("error")
        }.getOrNull() ?: "The server refused the change."
        e is IOException -> "Couldn't reach the server."
        else -> e.message ?: "Something went wrong."
    }

    private fun ScanScheduleDto.toScanSchedule() = ScanSchedule(
        libraryId = libraryId,
        libraryName = libraryName,
        intervalHours = intervalHours,
        lastRunAt = ScanSchedule.parseTime(lastRunAt),
        nextRunAt = ScanSchedule.parseTime(nextRunAt),
    )

    // ── Stats & Cache ─────────────────────────────────────────────────────────

    fun loadStats() {
        viewModelScope.launch {
            _state.update { it.copy(statsLoading = true, statsError = null) }
            runCatching { api.getAdminStats().toDomain() }
                .onSuccess { stats -> _state.update { it.copy(stats = stats, statsLoading = false) } }
                .onFailure { e -> _state.update { it.copy(statsLoading = false, statsError = e.message) } }
        }
    }

    fun clearCache() {
        viewModelScope.launch {
            _state.update { it.copy(clearingCache = true) }
            runCatching { api.clearCache() }
                .onSuccess { resp ->
                    _cacheCleared.tryEmit(resp.freedBytes)
                    loadStats()
                }
            _state.update { it.copy(clearingCache = false) }
        }
    }

    // ── Upload folder autocomplete ────────────────────────────────────────────

    private var _foldersForLibraryId = ""

    fun loadFoldersForLibrary(libraryId: String) {
        if (_foldersForLibraryId == libraryId) return
        _foldersForLibraryId = libraryId
        viewModelScope.launch {
            runCatching { api.getMedia(libraryId, 1, 200) }
                .onSuccess { page ->
                    _state.update {
                        it.copy(uploadFolders = page.items
                            .filter { m -> m.mediaType == "folder" }
                            .map(MediaDto::toDomain))
                    }
                }
        }
    }

    fun clearUploadStatus() {
        _state.update { it.copy(uploadError = null, uploadSuccess = null) }
    }

    // ── Upload ────────────────────────────────────────────────────────────────

    fun uploadFile(fileUri: Uri, libraryId: String, relativePath: String?) {
        viewModelScope.launch {
            _state.update { it.copy(uploadLoading = true, uploadError = null, uploadSuccess = null) }
            // viewModelScope runs on Main — the synchronous OkHttp call (and the
            // content-resolver reads) must move off it or every upload dies with
            // NetworkOnMainThreadException.
            runCatching {
                withContext(Dispatchers.IO) {
                    val baseUrl = prefs.serverUrl.first().trimEnd('/')
                    val token = prefs.token.first() ?: ""
                    val fileName = resolveFileName(fileUri)
                    context.contentResolver.openInputStream(fileUri)?.close()
                        ?: error("Cannot read selected file")

                    // Stream from the content URI instead of buffering the whole
                    // archive (often hundreds of MB) in memory.
                    val fileBody = object : RequestBody() {
                        override fun contentType() = "application/octet-stream".toMediaType()
                        override fun writeTo(sink: BufferedSink) {
                            val input = context.contentResolver.openInputStream(fileUri)
                                ?: throw IOException("Cannot read selected file")
                            input.source().use { sink.writeAll(it) }
                        }
                    }
                    val filePart = MultipartBody.Part.createFormData("file", fileName, fileBody)
                    val bodyBuilder = MultipartBody.Builder()
                        .setType(MultipartBody.FORM)
                        .addFormDataPart("libraryId", libraryId)
                        .addPart(filePart)
                    if (!relativePath.isNullOrBlank()) {
                        bodyBuilder.addFormDataPart("relativePath", relativePath)
                    }

                    val request = Request.Builder()
                        .url("$baseUrl/api/admin/upload")
                        .header("Authorization", "Bearer $token")
                        .post(bodyBuilder.build())
                        .build()

                    uploadClient.newCall(request).execute().use { response ->
                        val body = response.body?.string() ?: ""
                        if (!response.isSuccessful) {
                            val msg = runCatching { JSONObject(body).optString("error") }.getOrNull()
                            error(msg?.ifBlank { null } ?: "HTTP ${response.code}")
                        }
                        JSONObject(body).optString("message", "Upload complete.")
                    }
                }
            }
                .onSuccess { msg -> _state.update { it.copy(uploadLoading = false, uploadSuccess = msg) } }
                .onFailure { e ->
                    val msg = e.message ?: e.javaClass.simpleName
                    _state.update { it.copy(uploadLoading = false, uploadError = msg) }
                }
        }
    }

    private fun resolveFileName(uri: Uri): String =
        context.contentResolver.query(uri, null, null, null, null)?.use { cursor ->
            val idx = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
            cursor.moveToFirst()
            if (idx >= 0) cursor.getString(idx) else null
        } ?: uri.lastPathSegment ?: "upload"

    // ── Metadata API config ───────────────────────────────────────────────────

    fun loadApisConfig() {
        viewModelScope.launch {
            _state.update { it.copy(apisLoading = true, apisError = null) }
            runCatching { metadataRepo.getConfig() }
                .onSuccess { cfg ->
                    _state.update {
                        it.copy(
                            malKeySet = cfg.malClientIdSet,
                            cvKeySet = cfg.comicvineApiKeySet,
                            anilistClientIdSet = cfg.anilistClientIdSet,
                            anilistAvailable = cfg.anilistAvailable,
                            apisLoading = false,
                        )
                    }
                }
                .onFailure { e -> _state.update { it.copy(apisLoading = false, apisError = e.message) } }
        }
    }

    fun saveApiKeys(malClientId: String?, comicvineApiKey: String?, anilistClientId: String? = null) {
        viewModelScope.launch {
            _state.update { it.copy(apisSaving = true, apisError = null, apisSaveSuccess = false) }
            runCatching {
                metadataRepo.saveConfig(
                    malClientId = malClientId,
                    comicvineApiKey = comicvineApiKey,
                    anilistClientId = anilistClientId,
                )
            }
                .onSuccess {
                    _state.update {
                        it.copy(
                            apisSaving = false,
                            apisSaveSuccess = true,
                            malKeySet = if (!malClientId.isNullOrBlank()) true else it.malKeySet,
                            cvKeySet = if (!comicvineApiKey.isNullOrBlank()) true else it.cvKeySet,
                            anilistClientIdSet = if (!anilistClientId.isNullOrBlank()) true else it.anilistClientIdSet,
                            anilistAvailable = if (!anilistClientId.isNullOrBlank()) true else it.anilistAvailable,
                        )
                    }
                }
                .onFailure { e -> _state.update { it.copy(apisSaving = false, apisError = e.message) } }
        }
    }
}
