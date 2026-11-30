import 'dart:async';

import 'package:flutter/material.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/anilist_api.dart';
import '../../core/api/api_client.dart';

/// Finds the AniList series a library folder is, and matches it once the
/// user confirms it's the same series. Returns the series as it stands
/// afterwards, or null if the user backed out.
class AniListMatchDialog extends StatefulWidget {
  final ApiClient client;
  final String seriesId;
  final String folderTitle;

  /// A book library: only light novels are offered.
  final bool novels;

  const AniListMatchDialog({
    super.key,
    required this.client,
    required this.seriesId,
    required this.folderTitle,
    required this.novels,
  });

  static Future<AniListSeries?> show(
    BuildContext context, {
    required ApiClient client,
    required String seriesId,
    required String folderTitle,
    required bool novels,
  }) =>
      showDialog<AniListSeries>(
        context: context,
        builder: (_) => AniListMatchDialog(
          client: client,
          seriesId: seriesId,
          folderTitle: folderTitle,
          novels: novels,
        ),
      );

  @override
  State<AniListMatchDialog> createState() => _AniListMatchDialogState();
}

class _AniListMatchDialogState extends State<AniListMatchDialog> {
  late final _query = TextEditingController(text: _cleanTitle(widget.folderTitle));
  Timer? _debounce;
  List<AniListListItem>? _results;
  String? _error;
  bool _searching = false;
  bool _saving = false;

  /// The result the user picked, waiting for them to confirm it.
  AniListListItem? _picked;

  AniListApi get _api => AniListApi(widget.client);

  @override
  void initState() {
    super.initState();
    _search();
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _query.dispose();
    super.dispose();
  }

  /// The folder name without asides such as "(Light Novel)" or "[Digital]",
  /// which only get in the way of AniList's search.
  static String _cleanTitle(String title) =>
      title.replaceAll(RegExp(r'\([^)]*\)|\[[^\]]*\]|\{[^}]*\}'), ' ').replaceAll(RegExp(r'\s+'), ' ').trim();

  void _onChanged(String _) {
    _debounce?.cancel();
    _debounce = Timer(const Duration(milliseconds: 500), _search);
  }

  Future<void> _search() async {
    final query = _query.text.trim();
    if (query.isEmpty) {
      setState(() => _results = const []);
      return;
    }
    setState(() {
      _searching = true;
      _error = null;
    });
    try {
      final results = await _api.search(query, novels: widget.novels);
      if (!mounted || _query.text.trim() != query) return;
      setState(() => _results = results);
    } on AniListApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _searching = false);
    }
  }

  Future<void> _confirm(AniListListItem item) async {
    setState(() => _saving = true);
    try {
      final series = await _api.setMatch(widget.seriesId, item.media.id);
      if (mounted) Navigator.pop(context, series);
    } on AniListApiException catch (e) {
      if (!mounted) return;
      setState(() {
        _saving = false;
        _picked = null;
        _error = e.message;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final picked = _picked;
    return AlertDialog(
      title: Text(picked == null ? 'Find on AniList' : 'Same series?'),
      content: SizedBox(
        width: 520,
        height: 440,
        child: picked == null ? _searchBody(context) : _confirmBody(context, picked),
      ),
      actions: picked == null
          ? [TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel'))]
          : [
              TextButton(onPressed: _saving ? null : () => setState(() => _picked = null), child: const Text('Back')),
              FilledButton(
                onPressed: _saving ? null : () => _confirm(picked),
                child: _saving
                    ? const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2))
                    : const Text('Yes, match them'),
              ),
            ],
    );
  }

  Widget _searchBody(BuildContext context) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final results = _results;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        TextField(
          controller: _query,
          autofocus: true,
          decoration: InputDecoration(
            labelText: widget.novels ? 'Search light novels' : 'Search manga, manhwa and manhua',
            prefixIcon: const Icon(Icons.search),
            border: const OutlineInputBorder(),
            isDense: true,
          ),
          onChanged: _onChanged,
          onSubmitted: (_) => _search(),
        ),
        const SizedBox(height: 4),
        SizedBox(height: 4, child: _searching ? const LinearProgressIndicator() : null),
        if (_error != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_error!, style: muted)),
        const SizedBox(height: 4),
        Expanded(
          child: results == null
              ? const SizedBox.shrink()
              : results.isEmpty
                  ? Center(child: Text('Nothing on AniList by that name.', style: muted))
                  : ListView.builder(
                      itemCount: results.length,
                      itemBuilder: (context, i) {
                        final item = results[i];
                        return ListTile(
                          contentPadding: const EdgeInsets.symmetric(horizontal: 4),
                          leading: AniListCover(url: item.media.coverUrl),
                          title: Text(item.media.title, maxLines: 2, overflow: TextOverflow.ellipsis),
                          subtitle: Text(describeMedia(item.media, item.entry), style: muted),
                          onTap: () => setState(() => _picked = item),
                        );
                      },
                    ),
        ),
      ],
    );
  }

  Widget _confirmBody(BuildContext context, AniListListItem item) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text('Is the folder', style: muted),
        const SizedBox(height: 4),
        Row(children: [
          const Icon(Icons.folder_outlined, size: 20),
          const SizedBox(width: 8),
          Expanded(child: Text(widget.folderTitle, style: theme.textTheme.titleMedium)),
        ]),
        const SizedBox(height: 16),
        Text('the same series as', style: muted),
        const SizedBox(height: 8),
        Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          AniListCover(url: item.media.coverUrl, width: 64),
          const SizedBox(width: 12),
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(item.media.title, style: theme.textTheme.titleMedium),
              const SizedBox(height: 4),
              Text(describeMedia(item.media, item.entry), style: muted),
              if (item.media.siteUrl != null)
                TextButton.icon(
                  style: TextButton.styleFrom(padding: EdgeInsets.zero),
                  icon: const Icon(Icons.open_in_new, size: 16),
                  label: const Text('Check it on AniList'),
                  onPressed: () => launchUrl(Uri.parse(item.media.siteUrl!), mode: LaunchMode.externalApplication),
                ),
            ]),
          ),
        ]),
        const Spacer(),
        Text(
          'This only changes things for you. Rekindle then treats this folder as that series: '
          'reading it can update your AniList list, and importing your list can mark it read '
          'up to your progress there.',
          style: muted,
        ),
        if (_error != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_error!, style: muted)),
      ],
    );
  }
}

/// "Manhwa · 120 chapters · On your list: Reading", for a search result.
String describeMedia(AniListMediaInfo m, AniListEntry? entry) {
  final parts = [
    aniListKindLabel(m.kind),
    if (m.volumes != null) '${m.volumes} ${m.volumes == 1 ? 'volume' : 'volumes'}',
    if (m.chapters != null) '${m.chapters} ${m.chapters == 1 ? 'chapter' : 'chapters'}',
    if (m.status == 'RELEASING') 'Ongoing',
    if (entry != null) 'On your list: ${aniListStatusLabel(entry.status)}',
  ];
  return parts.join(' · ');
}

/// An AniList cover thumbnail, or a placeholder when there is none.
class AniListCover extends StatelessWidget {
  final String? url;
  final double width;
  const AniListCover({super.key, required this.url, this.width = 40});

  @override
  Widget build(BuildContext context) {
    final cs = Theme.of(context).colorScheme;
    final placeholder = Container(
      width: width,
      height: width * 1.45,
      color: cs.surfaceContainerHighest,
      child: Icon(Icons.menu_book_outlined, size: width * 0.5, color: cs.onSurfaceVariant),
    );
    return ClipRRect(
      borderRadius: BorderRadius.circular(4),
      child: url == null
          ? placeholder
          : Image.network(
              url!,
              width: width,
              height: width * 1.45,
              fit: BoxFit.cover,
              errorBuilder: (_, __, ___) => placeholder,
            ),
    );
  }
}
