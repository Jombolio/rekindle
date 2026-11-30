package com.rekindle.app.ui.screens

import androidx.compose.animation.animateContentSize
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.OpenInNew
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.BookmarkBorder
import androidx.compose.material.icons.filled.ExpandLess
import androidx.compose.material.icons.filled.ExpandMore
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Remove
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ElevatedCard
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExposedDropdownMenuBox
import androidx.compose.material3.ExposedDropdownMenuDefaults
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.MenuAnchorType
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.rekindle.app.domain.model.AniListAccount
import com.rekindle.app.domain.model.AniListListItem
import com.rekindle.app.domain.model.AniListScore
import com.rekindle.app.domain.model.AniListSeries
import com.rekindle.app.domain.model.aniListKindLabel
import com.rekindle.app.domain.model.aniListStatusLabel
import com.rekindle.app.domain.model.aniListStatuses
import kotlin.math.roundToInt

/**
 * The user's AniList entry for a manga or light novel series, under its
 * About section: status, score and progress, which they can change, whether
 * reading the series updates AniList on its own, and which AniList series
 * the folder is matched to. Linking the account and importing the AniList
 * list happen here too, for the server the series is on.
 */
@Composable
fun AniListSection(
    series: AniListSeries?,
    account: AniListAccount?,
    busy: Boolean,
    onLink: (String, (String?) -> Unit) -> Unit,
    onSave: (status: String?, score: Int?, progress: Int?, volumes: Int?) -> Unit,
    onSeriesAutoSync: (Boolean) -> Unit,
    onNumberKind: (String?) -> Unit,
    onAccountAutoSync: (Boolean) -> Unit,
    onUnlink: () -> Unit,
    onRetry: () -> Unit,
    onSearch: (String, (List<AniListListItem>?, String?) -> Unit) -> Unit,
    onMatch: (AniListListItem, (String?) -> Unit) -> Unit,
    onUnmatch: () -> Unit,
    onImported: (Int) -> Unit,
    modifier: Modifier = Modifier,
) {
    if (series == null) return
    var showLink by remember { mutableStateOf(false) }
    var showMatch by remember { mutableStateOf(false) }
    var showImport by remember { mutableStateOf(false) }

    if (showMatch) {
        AniListMatchDialog(
            folderTitle = series.seriesTitle.orEmpty(),
            novels = series.isBooks,
            onSearch = onSearch,
            onConfirm = { item, done -> onMatch(item) { error -> done(error); if (error == null) showMatch = false } },
            onDismiss = { showMatch = false },
        )
    }
    if (showImport) {
        AniListImportDialog(
            onDismiss = { showImport = false },
            onApplied = { marked -> showImport = false; onImported(marked) },
        )
    }

    if (showLink) {
        AniListLinkDialog(
            account = account,
            busy = busy,
            onLink = { token, done -> onLink(token) { error -> done(error); if (error == null) showLink = false } },
            onDismiss = { showLink = false },
        )
    }

    when (series.state) {
        "ok" -> EntryCard(
            series, busy, onSave, onSeriesAutoSync, onNumberKind, onAccountAutoSync, onUnlink,
            onChangeMatch = { showMatch = true },
            onUnmatch = onUnmatch,
            onImport = { showImport = true },
            modifier = modifier,
        )
        "not_linked" -> if (account?.available == true) {
            Row(
                modifier = modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Icon(
                    Icons.Default.BookmarkBorder, null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(16.dp).padding(start = 0.dp),
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    "Track this series on AniList",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.weight(1f),
                )
                TextButton(onClick = { showLink = true }) { Text("Link account") }
            }
        }
        "expired" -> NoticeCard("Your AniList sign-in has expired.", modifier) {
            TextButton(onClick = { showLink = true }) { Text("Reconnect") }
        }
        "no_match" -> if (series.seriesId != null) {
            NoticeCard(
                if (series.isBooks) "Not matched to a light novel on AniList yet."
                else "Not matched to a series on AniList yet.",
                modifier,
            ) {
                TextButton(onClick = { showMatch = true }, enabled = !busy) { Text("Find") }
                var menuOpen by remember { mutableStateOf(false) }
                Box {
                    IconButton(onClick = { menuOpen = true }) { Icon(Icons.Default.MoreVert, "AniList options") }
                    DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
                        DropdownMenuItem(
                            text = { Text("Import my AniList list") },
                            onClick = { menuOpen = false; showImport = true },
                        )
                    }
                }
            }
        }
        "unavailable" -> NoticeCard(series.error ?: "AniList isn't answering right now.", modifier) {
            IconButton(onClick = onRetry) { Icon(Icons.Default.Refresh, "Try again") }
        }
        else -> Unit // not_manga
    }
}

@Composable
private fun NoticeCard(text: String, modifier: Modifier, action: (@Composable () -> Unit)? = null) {
    ElevatedCard(modifier = modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier.padding(start = 16.dp, end = 8.dp, top = 8.dp, bottom = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(Icons.Default.BookmarkBorder, null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(8.dp))
            Text(
                text,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.weight(1f),
            )
            action?.invoke()
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
private fun EntryCard(
    s: AniListSeries,
    busy: Boolean,
    onSave: (String?, Int?, Int?, Int?) -> Unit,
    onSeriesAutoSync: (Boolean) -> Unit,
    onNumberKind: (String?) -> Unit,
    onAccountAutoSync: (Boolean) -> Unit,
    onUnlink: () -> Unit,
    onChangeMatch: () -> Unit,
    onUnmatch: () -> Unit,
    onImport: () -> Unit,
    modifier: Modifier,
) {
    val uriHandler = LocalUriHandler.current
    var expanded by rememberSaveable { mutableStateOf(false) }
    var menuOpen by remember { mutableStateOf(false) }
    var confirmUnlink by remember { mutableStateOf(false) }

    // Changes not saved yet; null is unchanged. Keyed on the entry so a saved
    // answer resets them.
    var status by remember(s.entry) { mutableStateOf<String?>(null) }
    var score by remember(s.entry) { mutableStateOf<Float?>(null) }
    var progress by remember(s.entry) { mutableStateOf<Int?>(null) }
    var volumes by remember(s.entry) { mutableStateOf<Int?>(null) }
    val dirty = status != null || score != null || progress != null || volumes != null

    val entry = s.entry
    val shownStatus = status ?: entry?.status
    val shownScore = score ?: AniListScore.fromRaw(entry?.score ?: 0, s.scoreFormat)
    val shownProgress = progress ?: entry?.progress ?: 0
    val shownVolumes = volumes ?: entry?.progressVolumes ?: 0
    val (maxScore, step) = AniListScore.range(s.scoreFormat)

    if (confirmUnlink) {
        AlertDialog(
            onDismissRequest = { confirmUnlink = false },
            title = { Text("Unlink AniList?") },
            text = {
                Text(
                    "This server will stop updating your AniList list and forget your choices for " +
                        "each series. Your AniList list itself is left as it is.",
                )
            },
            confirmButton = { TextButton(onClick = { confirmUnlink = false; onUnlink() }) { Text("Unlink") } },
            dismissButton = { TextButton(onClick = { confirmUnlink = false }) { Text("Cancel") } },
        )
    }

    ElevatedCard(modifier = modifier.fillMaxWidth()) {
        Column(Modifier.animateContentSize()) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable { expanded = !expanded }
                    .padding(start = 16.dp, end = 4.dp, top = 4.dp, bottom = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Icon(Icons.Default.BookmarkBorder, null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(8.dp))
                Text("AniList", style = MaterialTheme.typography.titleSmall)
                Spacer(Modifier.width(8.dp))
                Text(
                    if (expanded) s.title.orEmpty() else summary(s),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                Box {
                    IconButton(onClick = { menuOpen = true }) { Icon(Icons.Default.MoreVert, "AniList options") }
                    DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
                        s.siteUrl?.let { url ->
                            DropdownMenuItem(
                                text = { Text("Open on AniList") },
                                leadingIcon = { Icon(Icons.AutoMirrored.Filled.OpenInNew, null) },
                                onClick = { menuOpen = false; uriHandler.openUri(url) },
                            )
                        }
                        DropdownMenuItem(
                            text = { Text("Import my AniList list") },
                            onClick = { menuOpen = false; onImport() },
                            enabled = !busy,
                        )
                        DropdownMenuItem(
                            text = { Text("Change match") },
                            onClick = { menuOpen = false; onChangeMatch() },
                            enabled = !busy,
                        )
                        if (s.isConfirmedMatch) {
                            DropdownMenuItem(
                                text = { Text("Unmatch") },
                                onClick = { menuOpen = false; onUnmatch() },
                                enabled = !busy,
                            )
                        }
                        DropdownMenuItem(
                            text = { Text(if (s.accountAutoSync) "Stop updating AniList as I read" else "Update AniList as I read") },
                            onClick = { menuOpen = false; onAccountAutoSync(!s.accountAutoSync) },
                            enabled = !busy,
                        )
                        DropdownMenuItem(
                            text = { Text("Unlink AniList") },
                            onClick = { menuOpen = false; confirmUnlink = true },
                            enabled = !busy,
                        )
                    }
                }
                Icon(
                    if (expanded) Icons.Default.ExpandLess else Icons.Default.ExpandMore,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(end = 8.dp),
                )
            }

            if (!expanded) return@Column

            HorizontalDivider(Modifier.padding(horizontal = 16.dp))
            Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp)) {
                var statusOpen by remember { mutableStateOf(false) }
                ExposedDropdownMenuBox(expanded = statusOpen, onExpandedChange = { if (!busy) statusOpen = it }) {
                    OutlinedTextField(
                        value = shownStatus?.let(::aniListStatusLabel) ?: "Not on your list",
                        onValueChange = {},
                        readOnly = true,
                        label = { Text("Status") },
                        trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(statusOpen) },
                        modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable).fillMaxWidth(),
                    )
                    ExposedDropdownMenu(expanded = statusOpen, onDismissRequest = { statusOpen = false }) {
                        aniListStatuses.forEach { (value, label) ->
                            DropdownMenuItem(text = { Text(label) }, onClick = { status = value; statusOpen = false })
                        }
                    }
                }
                Spacer(Modifier.height(8.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                    Stepper("Chapters", shownProgress, s.totalChapters, !busy) { progress = it }
                    Stepper("Volumes", shownVolumes, s.totalVolumes, !busy) { volumes = it }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Score", style = MaterialTheme.typography.bodyMedium)
                    Slider(
                        value = shownScore.coerceIn(0f, maxScore),
                        onValueChange = { score = (it / step).roundToInt() * step },
                        valueRange = 0f..maxScore,
                        steps = ((maxScore / step).roundToInt() - 1).coerceAtLeast(0),
                        enabled = !busy,
                        modifier = Modifier.weight(1f).padding(horizontal = 8.dp),
                    )
                    Text(
                        AniListScore.label(shownScore, s.scoreFormat),
                        style = MaterialTheme.typography.bodyMedium,
                        modifier = Modifier.width(64.dp),
                    )
                }
                if (dirty || busy) {
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                        TextButton(
                            onClick = { status = null; score = null; progress = null; volumes = null },
                            enabled = !busy,
                        ) { Text("Discard") }
                        Spacer(Modifier.width(8.dp))
                        Button(
                            onClick = {
                                onSave(
                                    status ?: if (entry == null) "CURRENT" else null,
                                    score?.let { AniListScore.toRaw(it, s.scoreFormat) },
                                    progress,
                                    volumes,
                                )
                            },
                            enabled = !busy,
                        ) {
                            if (busy) CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                            else Text(if (entry == null) "Add to AniList" else "Save to AniList")
                        }
                    }
                }

                HorizontalDivider(Modifier.padding(vertical = 8.dp))
                val read = listOfNotNull(
                    s.readChapters?.let { "$it ${if (it == 1) "chapter" else "chapters"}" },
                    s.readVolumes?.let { "$it ${if (it == 1) "volume" else "volumes"}" },
                )
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("Update AniList as I read", style = MaterialTheme.typography.bodyMedium)
                        Text(
                            when {
                                !s.accountAutoSync -> "Turned off for your account (⋮ menu)."
                                read.isEmpty() -> "Finished chapters raise your progress. It never goes down."
                                else -> "Read here: ${read.joinToString(" · ")}. Progress only ever goes up."
                            },
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Switch(
                        checked = s.syncsAutomatically,
                        onCheckedChange = onSeriesAutoSync,
                        enabled = s.accountAutoSync && !busy,
                    )
                }
                if (s.hasBareNumbers || s.numberKind != null) {
                    Spacer(Modifier.height(8.dp))
                    Text(
                        "Some file names here only have a number, like “Series 01”. What are they?",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf("volume" to "Volumes", "chapter" to "Chapters", null to "Not sure").forEach { (kind, label) ->
                            FilterChip(
                                selected = s.numberKind == kind,
                                onClick = { if (s.numberKind != kind) onNumberKind(kind) },
                                label = { Text(label) },
                                enabled = !busy,
                            )
                        }
                    }
                }
                Spacer(Modifier.height(4.dp))
                Text(
                    listOfNotNull(
                        "Matched to ${s.title ?: "a series"}",
                        s.kind?.let(::aniListKindLabel),
                        if (s.isConfirmedMatch) "by you" else "from its metadata",
                    ).joinToString(" · "),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

@Composable
private fun Stepper(label: String, value: Int, total: Int?, enabled: Boolean, onChange: (Int) -> Unit) {
    val max = total?.takeIf { it > 0 } ?: 99_999
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(label, style = MaterialTheme.typography.bodyMedium)
        IconButton(onClick = { onChange(value - 1) }, enabled = enabled && value > 0) {
            Icon(Icons.Default.Remove, "One fewer", modifier = Modifier.size(18.dp))
        }
        Text(
            if (total != null && total > 0) "$value / $total" else "$value",
            style = MaterialTheme.typography.bodyMedium,
        )
        IconButton(onClick = { onChange(value + 1) }, enabled = enabled && value < max) {
            Icon(Icons.Default.Add, "One more", modifier = Modifier.size(18.dp))
        }
    }
}

/** "Reading · 12 / 100 ch · 8 / 10", or "Not on your list". */
private fun summary(s: AniListSeries): String {
    val e = s.entry ?: return if (s.syncsAutomatically) "Not on your list yet" else "Not on your list"
    val chapters = s.totalChapters?.let { "${e.progress} / $it ch" } ?: "${e.progress} ch"
    return listOfNotNull(
        aniListStatusLabel(e.status),
        chapters.takeIf { e.progress > 0 || e.progressVolumes == 0 },
        "${e.progressVolumes} vol".takeIf { e.progressVolumes > 0 },
        AniListScore.label(AniListScore.fromRaw(e.score, s.scoreFormat), s.scoreFormat).takeIf { e.score > 0 },
    ).joinToString(" · ")
}

@Composable
private fun AniListLinkDialog(
    account: AniListAccount?,
    busy: Boolean,
    onLink: (String, (String?) -> Unit) -> Unit,
    onDismiss: () -> Unit,
) {
    val uriHandler = LocalUriHandler.current
    var token by rememberSaveable { mutableStateOf("") }
    var error by remember { mutableStateOf<String?>(null) }
    val url = account?.authorizeUrl

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (account?.expired == true) "Reconnect AniList" else "Link AniList") },
        text = {
            Column {
                if (url == null) {
                    Text(
                        "This server can't link AniList accounts yet. An administrator needs to add an " +
                            "AniList client ID in Admin → APIs.",
                    )
                } else {
                    Text(
                        "1. Open AniList, sign in if asked, and approve Rekindle.\n" +
                            "2. AniList then shows a long token. Copy all of it and paste it below.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    Spacer(Modifier.height(12.dp))
                    OutlinedButton(onClick = { uriHandler.openUri(url) }) {
                        Icon(Icons.AutoMirrored.Filled.OpenInNew, null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text("Open AniList")
                    }
                    Spacer(Modifier.height(12.dp))
                    OutlinedTextField(
                        value = token,
                        onValueChange = { token = it; error = null },
                        label = { Text("Token") },
                        isError = error != null,
                        supportingText = error?.let { { Text(it) } },
                        maxLines = 3,
                        enabled = !busy,
                        modifier = Modifier.fillMaxWidth(),
                    )
                    Text(
                        "The token lets this server update your AniList list. It's kept encrypted and " +
                            "lasts a year; unlink from a series' AniList menu at any time.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        },
        confirmButton = {
            if (url != null) {
                TextButton(
                    onClick = { onLink(token) { error = it } },
                    enabled = token.isNotBlank() && !busy,
                ) { Text(if (busy) "Linking…" else "Link") }
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}
