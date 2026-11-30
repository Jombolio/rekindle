package com.rekindle.app.data.repository

import com.rekindle.app.data.api.RekindleApi
import com.rekindle.app.data.model.AniListAutoSyncRequest
import com.rekindle.app.data.model.AniListChoicesRequest
import com.rekindle.app.data.model.AniListEntryRequest
import com.rekindle.app.data.model.AniListImportApplyRequest
import com.rekindle.app.data.model.AniListLinkRequest
import com.rekindle.app.data.model.AniListMatchRequest
import com.rekindle.app.data.model.AniListRejectRequest
import com.rekindle.app.data.model.toDomain
import com.rekindle.app.domain.model.AniListAccount
import com.rekindle.app.domain.model.AniListImportPlan
import com.rekindle.app.domain.model.AniListListItem
import com.rekindle.app.domain.model.AniListSeries
import org.json.JSONObject
import retrofit2.HttpException
import javax.inject.Inject
import javax.inject.Singleton

/** An AniList call the server refused, with its reason. */
class AniListException(message: String, val code: String? = null) : Exception(message)

/**
 * The signed-in user's AniList account on the active server, and their
 * AniList entries for its manga series.
 */
@Singleton
class AniListRepository @Inject constructor(private val api: RekindleApi) {

    /** The account, or null when the server predates AniList linking. */
    suspend fun getAccount(): AniListAccount? = orNullIfMissing { api.getAniListAccount().toDomain() }

    /** The series [mediaId] belongs to, or null when the server predates AniList linking. */
    suspend fun getSeries(mediaId: String): AniListSeries? =
        orNullIfMissing { api.getAniListSeries(mediaId).toDomain() }

    /** Links the account whose token (or the AniList address showing it) was pasted. */
    suspend fun link(pasted: String): AniListAccount = call { api.linkAniList(AniListLinkRequest(pasted)).toDomain() }

    suspend fun unlink(): AniListAccount = call { api.unlinkAniList().toDomain() }

    suspend fun setAutoSync(autoSync: Boolean): AniListAccount =
        call { api.setAniListAutoSync(AniListAutoSyncRequest(autoSync)).toDomain() }

    /** Changes the user's entry. Null fields stay as they are; [score] is 0 to 100. */
    suspend fun saveEntry(
        mediaId: String,
        status: String? = null,
        score: Int? = null,
        progress: Int? = null,
        progressVolumes: Int? = null,
    ): AniListSeries = call {
        api.saveAniListEntry(mediaId, AniListEntryRequest(status, score, progress, progressVolumes)).toDomain()
    }

    /** Saves the user's choices for the series. Null leaves a choice as it was. */
    suspend fun setChoices(
        mediaId: String,
        autoSync: Boolean? = null,
        numberKind: String? = null,
        clearNumberKind: Boolean = false,
    ): AniListSeries = call {
        api.setAniListChoices(
            mediaId,
            AniListChoicesRequest(autoSync, numberKind, clearNumberKind.takeIf { it }),
        ).toDomain()
    }

    /** Matches the folder to the AniList series [anilistId], for this user. */
    suspend fun setMatch(mediaId: String, anilistId: Int): AniListSeries =
        call { api.setAniListMatch(mediaId, AniListMatchRequest(anilistId)).toDomain() }

    /** Forgets the user's match for the folder; its metadata counts again. */
    suspend fun clearMatch(mediaId: String): AniListSeries = call { api.clearAniListMatch(mediaId).toDomain() }

    /** Light novels when [novels]; otherwise manga, manhwa, manhua and one-shots. */
    suspend fun search(query: String, novels: Boolean): List<AniListListItem> = call {
        api.searchAniList(query, if (novels) "novel" else null).results.orEmpty().map { it.toDomain() }
    }

    /** What importing the user's list would do. Changes nothing. */
    suspend fun getImport(): AniListImportPlan = call { api.getAniListImport().toDomain() }

    /** Marks what AniList says the user read, in [seriesIds]. Returns how many files were marked. */
    suspend fun applyImport(seriesIds: List<String>): Int =
        call { api.applyAniListImport(AniListImportApplyRequest(seriesIds)).marked ?: 0 }

    /** Stops suggesting that the folder is [anilistId]. */
    suspend fun rejectSuggestion(seriesId: String, anilistId: Int) = call {
        val resp = api.rejectAniListSuggestion(AniListRejectRequest(seriesId, anilistId))
        if (!resp.isSuccessful) throw HttpException(resp)
    }

    private suspend fun <T> orNullIfMissing(block: suspend () -> T): T? = try {
        block()
    } catch (e: HttpException) {
        if (e.code() == 404) null else throw e
    }

    private suspend fun <T> call(block: suspend () -> T): T = try {
        block()
    } catch (e: HttpException) {
        val body = runCatching { e.response()?.errorBody()?.string() }.getOrNull()
        val json = body?.let { runCatching { JSONObject(it) }.getOrNull() }
        val message = json?.optString("error")?.takeIf { it.isNotBlank() } ?: "Server error ${e.code()}."
        throw AniListException(message, json?.optString("code")?.takeIf { it.isNotBlank() })
    } catch (e: java.io.IOException) {
        throw AniListException("Couldn't reach the server.")
    }
}
