import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/anilist_api.dart';
import '../../providers/anilist_provider.dart';
import '../../providers/auth_provider.dart';
import 'anilist_link_dialog.dart';
import 'anilist_match_dialog.dart';

/// The user's AniList entry for a manga or light novel series, shown under
/// its About section: status, score and progress, which they can change,
/// whether reading the series updates AniList on its own, and which AniList
/// series the folder is matched to.
class AniListCard extends ConsumerStatefulWidget {
  final String mediaId;
  const AniListCard({super.key, required this.mediaId});

  @override
  ConsumerState<AniListCard> createState() => _AniListCardState();
}

class _AniListCardState extends ConsumerState<AniListCard> {
  /// The latest answer from a change the user made, shown instead of the
  /// provider's until it loads again.
  AniListSeries? _latest;

  // Changes not saved yet; null fields are unchanged.
  String? _status;
  double? _score;
  int? _progress;
  int? _volumes;
  bool _saving = false;
  bool _expanded = false;

  bool get _dirty => _status != null || _score != null || _progress != null || _volumes != null;

  void _discard() => setState(() {
        _status = null;
        _score = null;
        _progress = null;
        _volumes = null;
      });

  Future<void> _run(Future<AniListSeries> Function(AniListApi api) call, {bool clearDraft = false}) async {
    setState(() => _saving = true);
    try {
      final result = await call(AniListApi(ref.read(apiClientProvider)));
      if (!mounted) return;
      setState(() {
        _latest = result;
        if (clearDraft) {
          _status = null;
          _score = null;
          _progress = null;
          _volumes = null;
        }
      });
    } on AniListApiException catch (e) {
      if (!mounted) return;
      if (e.code == 'expired') ref.invalidate(aniListSeriesProvider(widget.mediaId));
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(e.message)));
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  Future<void> _save(AniListSeries s) => _run(
        (api) => api.saveEntry(
          widget.mediaId,
          status: _status ?? (s.entry == null ? 'CURRENT' : null),
          score: _score == null ? null : AniListScore.toRaw(_score!, s.scoreFormat),
          progress: _progress,
          progressVolumes: _volumes,
        ),
        clearDraft: true,
      );

  /// Finds the series on AniList and matches the folder to it, once the
  /// user confirms it's the same series.
  Future<void> _match(AniListSeries s) async {
    final seriesId = s.seriesId;
    if (seriesId == null) return;
    final result = await AniListMatchDialog.show(
      context,
      client: ref.read(apiClientProvider),
      seriesId: seriesId,
      folderTitle: s.seriesTitle ?? '',
      novels: s.isBooks,
    );
    if (result != null && mounted) {
      setState(() {
        _latest = result;
        _expanded = true;
      });
    }
  }

  Future<void> _unmatch(AniListSeries s) async {
    final seriesId = s.seriesId;
    if (seriesId == null) return;
    await _run((api) => api.clearMatch(seriesId), clearDraft: true);
  }

  Future<void> _link() async {
    final linked = await AniListLinkDialog.show(context, ref.read(apiClientProvider));
    if (linked && mounted) {
      setState(() => _latest = null);
      ref.invalidate(aniListSeriesProvider(widget.mediaId));
    }
  }

  @override
  Widget build(BuildContext context) {
    final async = ref.watch(aniListSeriesProvider(widget.mediaId));
    ref.listen(aniListSeriesProvider(widget.mediaId), (_, __) {
      if (_latest != null) setState(() => _latest = null);
    });

    final series = _latest ?? async.valueOrNull;
    if (series == null) return const SizedBox.shrink();

    return switch (series.state) {
      'ok' => _card(context, _expanded ? _entryBody(context, series) : null, series: series),
      'not_linked' => _NotLinkedRow(onLink: _link),
      'expired' => _card(
          context,
          _NoticeRow(
            text: 'Your AniList sign-in has expired.',
            action: TextButton(onPressed: _link, child: const Text('Reconnect')),
          ),
        ),
      'no_match' => series.seriesId == null
          ? const SizedBox.shrink()
          : _card(
              context,
              _NoticeRow(
                text: series.isBooks
                    ? 'Not matched to a light novel on AniList yet.'
                    : 'Not matched to a series on AniList yet.',
                action: TextButton(
                  onPressed: _saving ? null : () => _match(series),
                  child: const Text('Find on AniList'),
                ),
              ),
            ),
      'unavailable' => _card(
          context,
          _NoticeRow(
            text: series.error ?? 'AniList isn\'t answering right now.',
            action: IconButton(
              icon: const Icon(Icons.refresh, size: 18),
              tooltip: 'Try again',
              onPressed: () => ref.invalidate(aniListSeriesProvider(widget.mediaId)),
            ),
          ),
        ),
      _ => const SizedBox.shrink(), // not_manga
    };
  }

  /// The card. With [series], the header toggles [body] and, while it's
  /// hidden, sums up the entry; without, [body] always shows.
  Widget _card(BuildContext context, Widget? body, {AniListSeries? series}) {
    final theme = Theme.of(context);
    final cs = theme.colorScheme;
    final muted = theme.textTheme.bodySmall?.copyWith(color: cs.onSurfaceVariant);
    final header = Padding(
      padding: const EdgeInsets.fromLTRB(16, 8, 8, 8),
      child: Row(children: [
        Icon(Icons.bookmark_outline, size: 18, color: cs.primary),
        const SizedBox(width: 8),
        Text('AniList', style: theme.textTheme.titleSmall),
        const SizedBox(width: 8),
        Expanded(
          child: Text(
            series == null ? '' : (_expanded ? (series.title ?? '') : _summary(series)),
            overflow: TextOverflow.ellipsis,
            style: muted,
          ),
        ),
        if (series?.siteUrl != null)
          IconButton(
            icon: const Icon(Icons.open_in_new, size: 18),
            tooltip: 'Open on AniList',
            visualDensity: VisualDensity.compact,
            onPressed: () => launchUrl(Uri.parse(series!.siteUrl!), mode: LaunchMode.externalApplication),
          ),
        if (series != null)
          Icon(_expanded ? Icons.expand_less : Icons.expand_more, color: cs.onSurfaceVariant),
      ]),
    );

    return Card(
      margin: const EdgeInsets.fromLTRB(12, 8, 12, 0),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (series != null)
            InkWell(
              borderRadius: BorderRadius.circular(12),
              onTap: () => setState(() => _expanded = !_expanded),
              child: header,
            )
          else
            header,
          if (body != null)
            Padding(padding: const EdgeInsets.fromLTRB(16, 0, 16, 12), child: body),
        ],
      ),
    );
  }

  /// "Reading · 12 / 100 ch · 8 / 10", or "Not on your list".
  static String _summary(AniListSeries s) {
    final e = s.entry;
    if (e == null) return s.syncsAutomatically ? 'Not on your list yet' : 'Not on your list';
    final chapters = s.totalChapters != null ? '${e.progress} / ${s.totalChapters} ch' : '${e.progress} ch';
    final parts = [
      aniListStatusLabel(e.status),
      if (e.progress > 0 || e.progressVolumes == 0) chapters,
      if (e.progressVolumes > 0) '${e.progressVolumes} vol',
      if (e.score > 0) AniListScore.label(AniListScore.fromRaw(e.score, s.scoreFormat), s.scoreFormat),
    ];
    return parts.join(' · ');
  }

  Widget _entryBody(BuildContext context, AniListSeries s) {
    final theme = Theme.of(context);
    final cs = theme.colorScheme;
    final muted = theme.textTheme.bodySmall?.copyWith(color: cs.onSurfaceVariant);
    final entry = s.entry;
    final (maxScore, step) = AniListScore.range(s.scoreFormat);

    final status = _status ?? entry?.status;
    final score = _score ?? AniListScore.fromRaw(entry?.score ?? 0, s.scoreFormat);
    final progress = _progress ?? entry?.progress ?? 0;
    final volumes = _volumes ?? entry?.progressVolumes ?? 0;

    final read = [
      if (s.readChapters != null) '${s.readChapters} ${s.readChapters == 1 ? 'chapter' : 'chapters'}',
      if (s.readVolumes != null) '${s.readVolumes} ${s.readVolumes == 1 ? 'volume' : 'volumes'}',
    ];

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Wrap(
          spacing: 16,
          runSpacing: 12,
          crossAxisAlignment: WrapCrossAlignment.center,
          children: [
            SizedBox(
              width: 170,
              child: DropdownButtonFormField<String>(
                value: status, // ignore: deprecated_member_use
                hint: const Text('Not on your list'),
                isDense: true,
                decoration: const InputDecoration(labelText: 'Status', border: OutlineInputBorder(), isDense: true),
                items: [
                  for (final (value, label) in aniListStatuses)
                    DropdownMenuItem(value: value, child: Text(label)),
                ],
                onChanged: _saving ? null : (v) => setState(() => _status = v),
              ),
            ),
            _Stepper(
              label: 'Chapters',
              value: progress,
              total: s.totalChapters,
              enabled: !_saving,
              onChanged: (v) => setState(() => _progress = v),
            ),
            _Stepper(
              label: 'Volumes',
              value: volumes,
              total: s.totalVolumes,
              enabled: !_saving,
              onChanged: (v) => setState(() => _volumes = v),
            ),
          ],
        ),
        const SizedBox(height: 8),
        Row(children: [
          Text('Score', style: theme.textTheme.bodyMedium),
          Expanded(
            child: Slider(
              value: score.clamp(0, maxScore).toDouble(),
              max: maxScore,
              divisions: (maxScore / step).round(),
              label: AniListScore.label(score, s.scoreFormat),
              onChanged: _saving ? null : (v) => setState(() => _score = v),
            ),
          ),
          SizedBox(
            width: 72,
            child: Text(AniListScore.label(score, s.scoreFormat), style: theme.textTheme.bodyMedium),
          ),
        ]),
        if (_dirty || _saving)
          Row(mainAxisAlignment: MainAxisAlignment.end, children: [
            TextButton(onPressed: _saving ? null : _discard, child: const Text('Discard')),
            const SizedBox(width: 8),
            FilledButton(
              onPressed: _saving ? null : () => _save(s),
              child: _saving
                  ? const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2))
                  : Text(entry == null ? 'Add to AniList' : 'Save to AniList'),
            ),
          ]),
        const Divider(height: 20),
        SwitchListTile(
          contentPadding: EdgeInsets.zero,
          dense: true,
          title: const Text('Update AniList as I read'),
          subtitle: Text(
            !s.accountAutoSync
                ? 'Turned off for your account in Settings → AniList.'
                : read.isEmpty
                    ? 'Finished chapters raise your progress. It never goes down.'
                    : 'Read here: ${read.join(' · ')}. Progress only ever goes up.',
            style: muted,
          ),
          value: s.syncsAutomatically,
          onChanged: !s.accountAutoSync || _saving
              ? null
              : (v) => _run((api) => api.setChoices(widget.mediaId, autoSync: v)),
        ),
        if (s.hasBareNumbers || s.numberKind != null) ...[
          const SizedBox(height: 4),
          Text(
            'Some file names here only have a number, like “Series 01”. What are they?',
            style: muted,
          ),
          const SizedBox(height: 6),
          Align(
            alignment: Alignment.centerLeft,
            child: SegmentedButton<String>(
              segments: const [
                ButtonSegment(value: 'volume', label: Text('Volumes')),
                ButtonSegment(value: 'chapter', label: Text('Chapters')),
                ButtonSegment(value: '', label: Text('Not sure')),
              ],
              selected: {s.numberKind ?? ''},
              onSelectionChanged: _saving
                  ? null
                  : (v) => _run((api) => v.first.isEmpty
                      ? api.setChoices(widget.mediaId, clearNumberKind: true)
                      : api.setChoices(widget.mediaId, numberKind: v.first)),
            ),
          ),
        ],
        const Divider(height: 20),
        Row(children: [
          Expanded(
            child: Text(
              [
                'Matched to ${s.title ?? 'a series'}',
                if (s.kind != null) aniListKindLabel(s.kind!),
                s.isConfirmedMatch ? 'by you' : 'from its metadata',
              ].join(' · '),
              style: muted,
            ),
          ),
          TextButton(onPressed: _saving ? null : () => _match(s), child: const Text('Change')),
          if (s.isConfirmedMatch)
            TextButton(
              onPressed: _saving ? null : () => _unmatch(s),
              child: const Text('Unmatch'),
            ),
        ]),
      ],
    );
  }
}

class _Stepper extends StatelessWidget {
  final String label;
  final int value;
  final int? total;
  final bool enabled;
  final ValueChanged<int> onChanged;

  const _Stepper({
    required this.label,
    required this.value,
    required this.total,
    required this.enabled,
    required this.onChanged,
  });

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final max = total != null && total! > 0 ? total! : 99999;
    return Row(mainAxisSize: MainAxisSize.min, children: [
      Text(label, style: theme.textTheme.bodyMedium),
      const SizedBox(width: 4),
      IconButton(
        icon: const Icon(Icons.remove, size: 18),
        tooltip: 'One fewer',
        visualDensity: VisualDensity.compact,
        onPressed: enabled && value > 0 ? () => onChanged(value - 1) : null,
      ),
      Text(total != null && total! > 0 ? '$value / $total' : '$value', style: theme.textTheme.bodyMedium),
      IconButton(
        icon: const Icon(Icons.add, size: 18),
        tooltip: 'One more',
        visualDensity: VisualDensity.compact,
        onPressed: enabled && value < max ? () => onChanged(value + 1) : null,
      ),
    ]);
  }
}

class _NoticeRow extends StatelessWidget {
  final String text;
  final Widget? action;
  const _NoticeRow({required this.text, this.action});

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Row(children: [
      Expanded(
        child: Text(text, style: theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant)),
      ),
      if (action != null) action!,
    ]);
  }
}

/// A quiet offer to link AniList, shown only when the server can link accounts.
class _NotLinkedRow extends ConsumerWidget {
  final VoidCallback onLink;
  const _NotLinkedRow({required this.onLink});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final account = ref.watch(_activeAccountProvider).valueOrNull;
    if (account == null || !account.available) return const SizedBox.shrink();
    final theme = Theme.of(context);
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 4, 12, 0),
      child: Row(children: [
        Icon(Icons.bookmark_outline, size: 16, color: theme.colorScheme.onSurfaceVariant),
        const SizedBox(width: 8),
        Expanded(
          child: Text(
            'Track this series on AniList',
            style: theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant),
          ),
        ),
        TextButton(onPressed: onLink, child: const Text('Link account')),
      ]),
    );
  }
}

final _activeAccountProvider = FutureProvider.autoDispose<AniListAccount?>((ref) async {
  final client = ref.watch(apiClientProvider);
  return AniListApi(client).getAccount();
});
