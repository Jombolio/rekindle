import 'package:flutter/material.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/anilist_api.dart';
import '../../core/api/api_client.dart';
import 'anilist_match_dialog.dart';

/// Imports the user's AniList list on one server: shows which series on it
/// are in the libraries, asks about title matches, lists what isn't there,
/// and marks what the user picks as read up to their AniList progress.
/// Returns true if anything was marked.
class AniListImportDialog extends StatefulWidget {
  final ApiClient client;
  final String serverName;
  const AniListImportDialog({super.key, required this.client, required this.serverName});

  static Future<bool> show(BuildContext context, {required ApiClient client, required String serverName}) async =>
      await showDialog<bool>(
        context: context,
        builder: (_) => AniListImportDialog(client: client, serverName: serverName),
      ) ??
      false;

  @override
  State<AniListImportDialog> createState() => _AniListImportDialogState();
}

class _AniListImportDialogState extends State<AniListImportDialog> {
  AniListImportPlan? _plan;
  String? _error;
  bool _applying = false;

  final _matched = <AniListImportRow>[];
  final _suggested = <AniListImportRow>[];

  /// Matched series the user wants marked.
  final _picked = <String>{};

  /// Suggestions being confirmed or turned down right now.
  final _busy = <String>{};

  AniListApi get _api => AniListApi(widget.client);

  static String _key(AniListImportRow r) => '${r.seriesId}:${r.media.id}';

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() {
      _plan = null;
      _error = null;
    });
    try {
      final plan = await _api.getImport();
      if (!mounted) return;
      setState(() {
        _plan = plan;
        _matched
          ..clear()
          ..addAll(plan.matched);
        _suggested
          ..clear()
          ..addAll(plan.suggested);
        _picked
          ..clear()
          ..addAll(plan.matched.where((r) => r.toMark > 0).map((r) => r.seriesId));
      });
    } on AniListApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    }
  }

  Future<void> _confirm(AniListImportRow row) async {
    setState(() => _busy.add(_key(row)));
    try {
      await _api.setMatch(row.seriesId, row.media.id);
      if (!mounted) return;
      setState(() {
        // One folder is one series: other suggestions for it go.
        _suggested.removeWhere((r) => r.seriesId == row.seriesId);
        _matched.add(row.confirmed());
        if (row.toMark > 0) _picked.add(row.seriesId);
      });
    } on AniListApiException catch (e) {
      _snack(e.message);
    } finally {
      if (mounted) setState(() => _busy.remove(_key(row)));
    }
  }

  Future<void> _reject(AniListImportRow row) async {
    setState(() => _busy.add(_key(row)));
    try {
      await _api.rejectSuggestion(row.seriesId, row.media.id);
      if (mounted) setState(() => _suggested.remove(row));
    } on AniListApiException catch (e) {
      _snack(e.message);
    } finally {
      if (mounted) setState(() => _busy.remove(_key(row)));
    }
  }

  Future<void> _apply() async {
    setState(() => _applying = true);
    try {
      final marked = await _api.applyImport(_picked.toList());
      if (!mounted) return;
      _snack(marked == 0
          ? 'Everything picked was already read.'
          : 'Marked $marked ${marked == 1 ? 'file' : 'files'} as read.');
      Navigator.pop(context, marked > 0);
    } on AniListApiException catch (e) {
      if (mounted) setState(() => _applying = false);
      _snack(e.message);
    }
  }

  void _snack(String message) {
    if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));
  }

  @override
  Widget build(BuildContext context) {
    final size = MediaQuery.sizeOf(context);
    final toMark = _matched.where((r) => _picked.contains(r.seriesId)).fold<int>(0, (n, r) => n + r.toMark);
    return AlertDialog(
      title: Text('Import from AniList · ${widget.serverName}'),
      contentPadding: const EdgeInsets.fromLTRB(0, 16, 0, 0),
      content: SizedBox(
        width: 760,
        height: size.height * 0.7,
        child: _body(context),
      ),
      actions: [
        TextButton(onPressed: _applying ? null : () => Navigator.pop(context, false), child: const Text('Close')),
        if (_plan?.isOk ?? false)
          FilledButton(
            onPressed: _applying || toMark == 0 ? null : _apply,
            child: _applying
                ? const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2))
                : Text(toMark == 0
                    ? 'Nothing to mark'
                    : 'Mark $toMark ${toMark == 1 ? 'file' : 'files'} as read'),
          ),
      ],
    );
  }

  Widget _body(BuildContext context) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final plan = _plan;

    if (_error != null) return _message(context, _error!, retry: true);
    if (plan == null) {
      return Center(
        child: Column(mainAxisSize: MainAxisSize.min, children: [
          const CircularProgressIndicator(),
          const SizedBox(height: 16),
          Text('Reading your AniList list…', style: muted),
        ]),
      );
    }
    switch (plan.state) {
      case 'not_linked':
        return _message(context, 'Link your AniList account on this server first.');
      case 'expired':
        return _message(context, 'Your AniList sign-in has expired. Reconnect it, then import again.');
      case 'ok':
        break;
      default:
        return _message(context, plan.error ?? 'AniList isn\'t answering right now.', retry: true);
    }

    return ListView(
      padding: const EdgeInsets.fromLTRB(24, 0, 24, 16),
      children: [
        Text(
          'Your manga, manhwa, manhua and light novels on AniList (never anime). Picked series '
          'are marked as read here up to your AniList progress. Nothing is unmarked, and '
          'nothing on AniList changes.',
          style: muted,
        ),
        const SizedBox(height: 16),
        _header(context, 'In your libraries', _matched.length),
        if (_matched.isEmpty)
          Padding(padding: const EdgeInsets.symmetric(vertical: 8), child: Text('None found.', style: muted)),
        for (final row in _matched) _matchedTile(context, row),
        if (_suggested.isNotEmpty) ...[
          const SizedBox(height: 16),
          _header(context, 'Possible matches', _suggested.length),
          Text('These folders have the same name as a series on your list. Check each one.', style: muted),
          for (final row in _suggested) _suggestedTile(context, row),
        ],
        if (plan.notInLibrary.isNotEmpty) ...[
          const SizedBox(height: 16),
          ExpansionTile(
            tilePadding: EdgeInsets.zero,
            title: _header(context, 'Not in your libraries', plan.notInLibrary.length),
            subtitle: Text(
              'On your list, but no folder here is matched to them. A folder can be matched by hand '
              'from its AniList card.',
              style: muted,
            ),
            children: [
              for (final item in plan.notInLibrary)
                ListTile(
                  dense: true,
                  contentPadding: EdgeInsets.zero,
                  leading: AniListCover(url: item.media.coverUrl, width: 32),
                  title: Text(item.media.title),
                  subtitle: Text(_entryText(item.media, item.entry), style: muted),
                  trailing: _openButton(item.media),
                ),
            ],
          ),
        ],
      ],
    );
  }

  Widget _matchedTile(BuildContext context, AniListImportRow row) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final sameName = row.media.title.toLowerCase() == row.seriesTitle.toLowerCase();
    return CheckboxListTile(
      contentPadding: EdgeInsets.zero,
      controlAffinity: ListTileControlAffinity.leading,
      value: _picked.contains(row.seriesId),
      onChanged: row.toMark == 0 || _applying
          ? null
          : (v) => setState(() => v == true ? _picked.add(row.seriesId) : _picked.remove(row.seriesId)),
      secondary: _openButton(row.media),
      title: Text(sameName ? row.seriesTitle : '${row.seriesTitle}  →  ${row.media.title}'),
      subtitle: Text(
        [
          row.libraryName,
          _entryText(row.media, row.entry),
          'Read here: ${row.finished} of ${row.archives}',
          row.toMark == 0
              ? 'Nothing to mark'
              : 'Marks ${row.toMark} ${row.toMark == 1 ? 'file' : 'files'}',
        ].join(' · '),
        style: muted,
      ),
    );
  }

  Widget _suggestedTile(BuildContext context, AniListImportRow row) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final busy = _busy.contains(_key(row));
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 6),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        AniListCover(url: row.media.coverUrl, width: 40),
        const SizedBox(width: 12),
        Expanded(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text.rich(TextSpan(children: [
              const TextSpan(text: 'Is '),
              TextSpan(text: row.seriesTitle, style: const TextStyle(fontWeight: FontWeight.w600)),
              TextSpan(text: ' in ${row.libraryName} the same series as '),
              TextSpan(text: row.media.title, style: const TextStyle(fontWeight: FontWeight.w600)),
              const TextSpan(text: '?'),
            ])),
            const SizedBox(height: 2),
            Text(
              [
                _entryText(row.media, row.entry),
                if (row.toMark > 0) 'Would mark ${row.toMark} ${row.toMark == 1 ? 'file' : 'files'}',
              ].join(' · '),
              style: muted,
            ),
          ]),
        ),
        if (_openButton(row.media) case final open?) open,
        TextButton(onPressed: busy ? null : () => _reject(row), child: const Text('Not this')),
        const SizedBox(width: 4),
        FilledButton.tonal(onPressed: busy ? null : () => _confirm(row), child: const Text('Same series')),
      ]),
    );
  }

  Widget? _openButton(AniListMediaInfo media) => media.siteUrl == null
      ? null
      : IconButton(
          icon: const Icon(Icons.open_in_new, size: 18),
          tooltip: 'Open on AniList',
          onPressed: () => launchUrl(Uri.parse(media.siteUrl!), mode: LaunchMode.externalApplication),
        );

  /// "Light novel · Reading · Vol 3 / 16".
  static String _entryText(AniListMediaInfo m, AniListEntry? e) {
    final parts = [aniListKindLabel(m.kind)];
    if (e != null) {
      parts.add(aniListStatusLabel(e.status));
      if (e.progress > 0) parts.add(m.chapters != null ? 'Ch ${e.progress} / ${m.chapters}' : 'Ch ${e.progress}');
      if (e.progressVolumes > 0) {
        parts.add(m.volumes != null ? 'Vol ${e.progressVolumes} / ${m.volumes}' : 'Vol ${e.progressVolumes}');
      }
    }
    return parts.join(' · ');
  }

  Widget _header(BuildContext context, String title, int count) => Padding(
        padding: const EdgeInsets.only(bottom: 4),
        child: Text('$title ($count)', style: Theme.of(context).textTheme.titleSmall),
      );

  Widget _message(BuildContext context, String text, {bool retry = false}) => Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Text(text, textAlign: TextAlign.center),
            if (retry) ...[
              const SizedBox(height: 12),
              FilledButton.tonal(onPressed: _load, child: const Text('Try again')),
            ],
          ]),
        ),
      );
}
