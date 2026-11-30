package com.rekindle.app.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.MenuBook
import androidx.compose.material.icons.automirrored.filled.OpenInNew
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.ExpandLess
import androidx.compose.material.icons.filled.ExpandMore
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.hilt.navigation.compose.hiltViewModel
import coil.compose.AsyncImage
import com.rekindle.app.domain.model.AniListImportRow
import com.rekindle.app.domain.model.AniListListItem
import com.rekindle.app.domain.model.describeAniList
import com.rekindle.app.ui.viewmodel.AniListImportViewModel
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * Imports the user's AniList list on the active server, full screen: series
 * found in the libraries, title matches to confirm, and what isn't here.
 * [onApplied] gets how many files were marked as read.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AniListImportDialog(onDismiss: () -> Unit, onApplied: (Int) -> Unit) {
    val vm: AniListImportViewModel = hiltViewModel()
    val state by vm.state.collectAsState()
    val snackbar = remember { SnackbarHostState() }
    val uriHandler = LocalUriHandler.current
    var showMissing by remember { mutableStateOf(false) }

    LaunchedEffect(Unit) { vm.load() }
    LaunchedEffect(state.message) {
        state.message?.let { snackbar.showSnackbar(it); vm.dismissMessage() }
    }
    LaunchedEffect(state.marked) {
        state.marked?.let { onApplied(it) }
    }

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Scaffold(
            topBar = {
                TopAppBar(
                    title = { Text("Import from AniList") },
                    navigationIcon = { IconButton(onClick = onDismiss) { Icon(Icons.Default.Close, "Close") } },
                )
            },
            snackbarHost = { SnackbarHost(snackbar) },
            bottomBar = {
                if (state.plan?.state == "ok") {
                    Surface(tonalElevation = 3.dp) {
                        Button(
                            onClick = vm::apply,
                            enabled = state.toMark > 0 && !state.applying,
                            modifier = Modifier.fillMaxWidth().padding(16.dp),
                        ) {
                            if (state.applying) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                            else Text(
                                if (state.toMark == 0) "Nothing to mark"
                                else "Mark ${state.toMark} ${if (state.toMark == 1) "file" else "files"} as read",
                            )
                        }
                    }
                }
            },
        ) { padding ->
            Box(Modifier.padding(padding).fillMaxSize()) {
                val plan = state.plan
                when {
                    state.loading -> Column(
                        Modifier.align(Alignment.Center),
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        CircularProgressIndicator()
                        Spacer(Modifier.height(16.dp))
                        Text("Reading your AniList list…", style = MaterialTheme.typography.bodyMedium)
                    }
                    state.error != null -> Message(state.error!!, onRetry = vm::load)
                    plan == null -> Unit
                    plan.state == "not_linked" -> Message("Link your AniList account on this server first.")
                    plan.state == "expired" -> Message("Your AniList sign-in has expired. Reconnect it, then import again.")
                    plan.state != "ok" -> Message(plan.error ?: "AniList isn't answering right now.", onRetry = vm::load)
                    else -> LazyColumn(Modifier.fillMaxSize()) {
                        item {
                            Muted(
                                "Your manga, manhwa, manhua and light novels on AniList (never anime). Picked " +
                                    "series are marked as read here up to your AniList progress. Nothing is " +
                                    "unmarked, and nothing on AniList changes.",
                                Modifier.padding(16.dp),
                            )
                        }
                        item { Header("In your libraries", state.matched.size) }
                        if (state.matched.isEmpty()) item { Muted("None found.", Modifier.padding(horizontal = 16.dp)) }
                        items(state.matched, key = { "m:${it.seriesId}:${it.media.id}" }) { row ->
                            MatchedRow(row, picked = row.seriesId in state.picked, enabled = !state.applying) {
                                vm.setPicked(row, it)
                            }
                        }
                        if (state.suggested.isNotEmpty()) {
                            item { Header("Possible matches", state.suggested.size) }
                            item {
                                Muted(
                                    "These folders have the same name as a series on your list. Check each one.",
                                    Modifier.padding(horizontal = 16.dp),
                                )
                            }
                            items(state.suggested, key = { "s:${it.seriesId}:${it.media.id}" }) { row ->
                                SuggestedRow(
                                    row,
                                    busy = "${row.seriesId}:${row.media.id}" in state.busy,
                                    onConfirm = { vm.confirm(row) },
                                    onReject = { vm.reject(row) },
                                )
                            }
                        }
                        if (plan.notInLibrary.isNotEmpty()) {
                            item {
                                Row(
                                    Modifier.fillMaxWidth().clickable { showMissing = !showMissing }.padding(end = 16.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                ) {
                                    Box(Modifier.weight(1f)) { Header("Not in your libraries", plan.notInLibrary.size) }
                                    Icon(if (showMissing) Icons.Default.ExpandLess else Icons.Default.ExpandMore, null)
                                }
                            }
                            if (showMissing) {
                                item {
                                    Muted(
                                        "On your list, but no folder here is matched to them. Match a folder by " +
                                            "hand from its AniList card.",
                                        Modifier.padding(horizontal = 16.dp),
                                    )
                                }
                                items(plan.notInLibrary, key = { "n:${it.media.id}" }) { item ->
                                    ListItem(
                                        leadingContent = { Cover(item.media.coverUrl, 32.dp) },
                                        headlineContent = { Text(item.media.title) },
                                        supportingContent = { Text(describeAniList(item.media, item.entry)) },
                                        trailingContent = item.media.siteUrl?.let { url ->
                                            {
                                                IconButton(onClick = { uriHandler.openUri(url) }) {
                                                    Icon(Icons.AutoMirrored.Filled.OpenInNew, "Open on AniList")
                                                }
                                            }
                                        },
                                    )
                                }
                            }
                        }
                        item { Spacer(Modifier.height(24.dp)) }
                    }
                }
            }
        }
    }
}

@Composable
private fun MatchedRow(row: AniListImportRow, picked: Boolean, enabled: Boolean, onPicked: (Boolean) -> Unit) {
    val sameName = row.media.title.equals(row.seriesTitle, ignoreCase = true)
    ListItem(
        leadingContent = {
            Checkbox(checked = picked, onCheckedChange = onPicked, enabled = enabled && row.toMark > 0)
        },
        headlineContent = { Text(if (sameName) row.seriesTitle else "${row.seriesTitle} → ${row.media.title}") },
        supportingContent = {
            Text(
                listOf(
                    row.libraryName,
                    describeAniList(row.media, row.entry),
                    "Read here: ${row.finished} of ${row.archives}",
                    if (row.toMark == 0) "Nothing to mark"
                    else "Marks ${row.toMark} ${if (row.toMark == 1) "file" else "files"}",
                ).joinToString(" · "),
            )
        },
        modifier = Modifier.clickable(enabled = enabled && row.toMark > 0) { onPicked(!picked) },
    )
}

@Composable
private fun SuggestedRow(row: AniListImportRow, busy: Boolean, onConfirm: () -> Unit, onReject: () -> Unit) {
    val uriHandler = LocalUriHandler.current
    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)) {
        Row(verticalAlignment = Alignment.Top) {
            Cover(row.media.coverUrl, 40.dp)
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(
                    buildAnnotatedString {
                        append("Is ")
                        withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append(row.seriesTitle) }
                        append(" in ${row.libraryName} the same series as ")
                        withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append(row.media.title) }
                        append("?")
                    },
                    style = MaterialTheme.typography.bodyMedium,
                )
                Muted(
                    listOfNotNull(
                        describeAniList(row.media, row.entry),
                        row.toMark.takeIf { it > 0 }?.let { "Would mark $it ${if (it == 1) "file" else "files"}" },
                    ).joinToString(" · "),
                )
            }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
            row.media.siteUrl?.let { url ->
                IconButton(onClick = { uriHandler.openUri(url) }) { Icon(Icons.AutoMirrored.Filled.OpenInNew, "Open on AniList") }
            }
            TextButton(onClick = onReject, enabled = !busy) { Text("Not this") }
            Spacer(Modifier.width(4.dp))
            FilledTonalButton(onClick = onConfirm, enabled = !busy) { Text("Same series") }
        }
        HorizontalDivider()
    }
}

/**
 * Finds the AniList series a folder is, and matches it once the user
 * confirms it's the same series. [onSearch] answers with results or an
 * error; [onConfirm] answers with an error, or null once it's matched.
 */
@Composable
fun AniListMatchDialog(
    folderTitle: String,
    novels: Boolean,
    onSearch: (String, (List<AniListListItem>?, String?) -> Unit) -> Unit,
    onConfirm: (AniListListItem, (String?) -> Unit) -> Unit,
    onDismiss: () -> Unit,
) {
    val uriHandler = LocalUriHandler.current
    val scope = rememberCoroutineScope()
    var query by remember { mutableStateOf(cleanTitle(folderTitle)) }
    var results by remember { mutableStateOf<List<AniListListItem>?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var searching by remember { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    var picked by remember { mutableStateOf<AniListListItem?>(null) }
    var pending by remember { mutableStateOf<Job?>(null) }

    fun search(text: String, wait: Boolean) {
        pending?.cancel()
        pending = scope.launch {
            if (wait) delay(500)
            if (text.isBlank()) { results = emptyList(); return@launch }
            searching = true
            error = null
            onSearch(text.trim()) { found, failure ->
                if (query.trim() == text.trim()) {
                    results = found ?: results
                    error = failure
                }
                searching = false
            }
        }
    }

    LaunchedEffect(Unit) { search(query, wait = false) }

    val chosen = picked
    AlertDialog(
        onDismissRequest = { if (!saving) onDismiss() },
        title = { Text(if (chosen == null) "Find on AniList" else "Same series?") },
        text = {
            if (chosen == null) {
                Column {
                    OutlinedTextField(
                        value = query,
                        onValueChange = { query = it; search(it, wait = true) },
                        label = { Text(if (novels) "Search light novels" else "Search manga, manhwa and manhua") },
                        leadingIcon = { Icon(Icons.Default.Search, null) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                    )
                    Box(Modifier.height(4.dp).fillMaxWidth()) {
                        if (searching) LinearProgressIndicator(Modifier.fillMaxWidth())
                    }
                    error?.let { Muted(it) }
                    val list = results
                    when {
                        list == null -> Unit
                        list.isEmpty() -> Muted("Nothing on AniList by that name.", Modifier.padding(top = 12.dp))
                        else -> LazyColumn(Modifier.height(360.dp)) {
                            items(list, key = { it.media.id }) { item ->
                                ListItem(
                                    leadingContent = { Cover(item.media.coverUrl, 40.dp) },
                                    headlineContent = { Text(item.media.title, maxLines = 2, overflow = TextOverflow.Ellipsis) },
                                    supportingContent = { Text(describeAniList(item.media, item.entry)) },
                                    modifier = Modifier.clickable { picked = item },
                                )
                            }
                        }
                    }
                }
            } else {
                Column {
                    Muted("Is the folder")
                    Text(folderTitle, style = MaterialTheme.typography.titleMedium)
                    Spacer(Modifier.height(12.dp))
                    Muted("the same series as")
                    Spacer(Modifier.height(8.dp))
                    Row(verticalAlignment = Alignment.Top) {
                        Cover(chosen.media.coverUrl, 56.dp)
                        Spacer(Modifier.width(12.dp))
                        Column(Modifier.weight(1f)) {
                            Text(chosen.media.title, style = MaterialTheme.typography.titleMedium)
                            Muted(describeAniList(chosen.media, chosen.entry))
                            chosen.media.siteUrl?.let { url ->
                                TextButton(onClick = { uriHandler.openUri(url) }) { Text("Check it on AniList") }
                            }
                        }
                    }
                    Spacer(Modifier.height(12.dp))
                    Muted(
                        "This only changes things for you. Rekindle then treats this folder as that series: " +
                            "reading it can update your AniList list, and importing your list can mark it " +
                            "read up to your progress there.",
                    )
                    error?.let { Muted(it, Modifier.padding(top = 8.dp)) }
                }
            }
        },
        confirmButton = {
            if (chosen != null) {
                TextButton(
                    onClick = {
                        saving = true
                        onConfirm(chosen) { failure ->
                            saving = false
                            if (failure != null) { error = failure; picked = null }
                        }
                    },
                    enabled = !saving,
                ) { Text(if (saving) "Matching…" else "Yes, match them") }
            }
        },
        dismissButton = {
            if (chosen == null) TextButton(onClick = onDismiss) { Text("Cancel") }
            else TextButton(onClick = { picked = null }, enabled = !saving) { Text("Back") }
        },
    )
}

/** The folder name without asides such as "(Light Novel)", which only get in the way of a search. */
private fun cleanTitle(title: String): String =
    title.replace(Regex("""\([^)]*\)|\[[^\]]*]|\{[^}]*}"""), " ").replace(Regex("""\s+"""), " ").trim()

@Composable
private fun Cover(url: String?, width: Dp) {
    val modifier = Modifier
        .width(width)
        .height(width * 1.45f)
        .clip(RoundedCornerShape(4.dp))
        .background(MaterialTheme.colorScheme.surfaceVariant)
    if (url == null) {
        Box(modifier, contentAlignment = Alignment.Center) {
            Icon(Icons.AutoMirrored.Filled.MenuBook, null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    } else {
        AsyncImage(model = url, contentDescription = null, contentScale = ContentScale.Crop, modifier = modifier)
    }
}

@Composable
private fun Header(title: String, count: Int) {
    Text(
        "$title ($count)",
        style = MaterialTheme.typography.titleSmall,
        modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 16.dp, bottom = 4.dp),
    )
}

@Composable
private fun Muted(text: String, modifier: Modifier = Modifier) {
    Text(
        text,
        style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = modifier,
    )
}

@Composable
private fun Message(text: String, onRetry: (() -> Unit)? = null) {
    Column(
        Modifier.fillMaxSize().padding(24.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(text, style = MaterialTheme.typography.bodyMedium)
        if (onRetry != null) {
            Spacer(Modifier.height(12.dp))
            FilledTonalButton(onClick = onRetry) { Text("Try again") }
        }
    }
}
