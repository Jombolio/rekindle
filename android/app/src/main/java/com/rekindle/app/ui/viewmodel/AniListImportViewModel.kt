package com.rekindle.app.ui.viewmodel

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.rekindle.app.data.repository.AniListException
import com.rekindle.app.data.repository.AniListRepository
import com.rekindle.app.domain.model.AniListImportPlan
import com.rekindle.app.domain.model.AniListImportRow
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import javax.inject.Inject

data class AniListImportState(
    val loading: Boolean = true,
    /** A request that failed; the plan can be loaded again. */
    val error: String? = null,
    val plan: AniListImportPlan? = null,
    val matched: List<AniListImportRow> = emptyList(),
    val suggested: List<AniListImportRow> = emptyList(),
    /** Matched series the user wants marked. */
    val picked: Set<String> = emptySet(),
    /** Suggestions being confirmed or turned down, by "seriesId:anilistId". */
    val busy: Set<String> = emptySet(),
    val applying: Boolean = false,
    val message: String? = null,
    /** Set once applied: how many files were marked. */
    val marked: Int? = null,
) {
    val toMark: Int get() = matched.filter { it.seriesId in picked }.sumOf { it.toMark }
}

/**
 * Importing the user's AniList list on the active server: what's in the
 * libraries, which title matches to confirm, and marking what they pick as
 * read up to their AniList progress.
 */
@HiltViewModel
class AniListImportViewModel @Inject constructor(
    private val repo: AniListRepository,
) : ViewModel() {

    private val _state = MutableStateFlow(AniListImportState())
    val state = _state.asStateFlow()

    fun load() {
        _state.value = AniListImportState(loading = true)
        viewModelScope.launch {
            try {
                val plan = repo.getImport()
                _state.value = AniListImportState(
                    loading = false,
                    plan = plan,
                    matched = plan.matched,
                    suggested = plan.suggested,
                    picked = plan.matched.filter { it.toMark > 0 }.map { it.seriesId }.toSet(),
                )
            } catch (e: AniListException) {
                _state.value = AniListImportState(loading = false, error = e.message)
            }
        }
    }

    fun setPicked(row: AniListImportRow, picked: Boolean) = _state.update {
        it.copy(picked = if (picked) it.picked + row.seriesId else it.picked - row.seriesId)
    }

    fun confirm(row: AniListImportRow) = withBusy(row) {
        repo.setMatch(row.seriesId, row.media.id)
        _state.update { st ->
            st.copy(
                // One folder is one series: other suggestions for it go.
                suggested = st.suggested.filter { it.seriesId != row.seriesId },
                matched = st.matched + row.copy(matchedBy = "confirmed"),
                picked = if (row.toMark > 0) st.picked + row.seriesId else st.picked,
            )
        }
    }

    fun reject(row: AniListImportRow) = withBusy(row) {
        repo.rejectSuggestion(row.seriesId, row.media.id)
        _state.update { st -> st.copy(suggested = st.suggested - row) }
    }

    fun apply() {
        val ids = _state.value.picked.toList()
        if (ids.isEmpty() || _state.value.applying) return
        _state.update { it.copy(applying = true) }
        viewModelScope.launch {
            try {
                val marked = repo.applyImport(ids)
                _state.update { it.copy(applying = false, marked = marked) }
            } catch (e: AniListException) {
                _state.update { it.copy(applying = false, message = e.message) }
            }
        }
    }

    fun dismissMessage() = _state.update { it.copy(message = null) }

    private fun withBusy(row: AniListImportRow, block: suspend () -> Unit) {
        val key = "${row.seriesId}:${row.media.id}"
        if (key in _state.value.busy) return
        _state.update { it.copy(busy = it.busy + key) }
        viewModelScope.launch {
            try {
                block()
            } catch (e: AniListException) {
                _state.update { it.copy(message = e.message) }
            }
            _state.update { it.copy(busy = it.busy - key) }
        }
    }
}
