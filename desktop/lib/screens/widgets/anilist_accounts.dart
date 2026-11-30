import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/anilist_api.dart';
import '../../core/models/server_source.dart';
import '../../providers/anilist_provider.dart';
import '../../providers/auth_provider.dart';
import '../../providers/chapter_provider.dart';
import '../../providers/progress_summary_provider.dart';
import '../../providers/sources_provider.dart';
import 'anilist_import_dialog.dart';
import 'anilist_link_dialog.dart';

/// Settings → AniList: the user's AniList account on each server they're
/// signed in to. Each server keeps its own link.
class AniListAccountsSection extends ConsumerWidget {
  const AniListAccountsSection({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final sources = ref.watch(sourcesProvider).where((s) => s.token != null).toList();
    final theme = Theme.of(context);

    if (sources.isEmpty) {
      return Card(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Text('Sign in to a server to link your AniList account there.',
              style: theme.textTheme.bodyMedium),
        ),
      );
    }

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(4, 0, 4, 8),
          child: Text(
            'Linking lets you set a manga or light novel series\' status, score and progress on '
            'AniList from its chapter list, and can raise your progress as you finish chapters. '
            'Import your list to mark what you\'ve read on AniList as read here. Each server you '
            'use keeps its own link.',
            style: theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant),
          ),
        ),
        for (final source in sources) _SourceCard(source: source),
      ],
    );
  }
}

class _SourceCard extends ConsumerStatefulWidget {
  final ServerSource source;
  const _SourceCard({required this.source});

  @override
  ConsumerState<_SourceCard> createState() => _SourceCardState();
}

class _SourceCardState extends ConsumerState<_SourceCard> {
  bool _busy = false;

  AniListApi get _api => AniListApi(clientForSource(ref.read(sourcesProvider.notifier), widget.source));

  Future<void> _run(Future<void> Function() action) async {
    setState(() => _busy = true);
    try {
      await action();
      ref.invalidate(aniListAccountProvider(widget.source.id));
    } on AniListApiException catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(e.message)));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _link() async {
    final client = clientForSource(ref.read(sourcesProvider.notifier), widget.source);
    if (await AniListLinkDialog.show(context, client)) {
      ref.invalidate(aniListAccountProvider(widget.source.id));
    }
  }

  Future<void> _import() async {
    final client = clientForSource(ref.read(sourcesProvider.notifier), widget.source);
    final marked = await AniListImportDialog.show(context, client: client, serverName: widget.source.name);
    if (marked) {
      // Chapter lists and covers show the new read marks.
      ref.invalidate(progressSummariesProvider);
      ref.invalidate(chapterProvider);
    }
  }

  Future<void> _unlink(String name) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Unlink AniList?'),
        content: Text(
          '${widget.source.name} will stop updating $name\'s AniList list and forget your '
          'choices for each series. Your AniList list itself is left as it is.',
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('Unlink')),
        ],
      ),
    );
    if (ok == true) await _run(() => _api.unlink());
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final async = ref.watch(aniListAccountProvider(widget.source.id));

    Widget body = async.when(
      loading: () => const Padding(
        padding: EdgeInsets.symmetric(vertical: 8),
        child: LinearProgressIndicator(),
      ),
      error: (_, __) => Row(children: [
        Expanded(child: Text('Couldn\'t reach this server.', style: muted)),
        IconButton(
          icon: const Icon(Icons.refresh),
          tooltip: 'Try again',
          onPressed: () => ref.invalidate(aniListAccountProvider(widget.source.id)),
        ),
      ]),
      data: (account) {
        if (account == null) {
          return Text('This server is too old to link AniList accounts.', style: muted);
        }
        if (!account.linked) {
          return Row(children: [
            Expanded(
              child: Text(
                account.available
                    ? 'Not linked.'
                    : 'Not available: an administrator needs to add an AniList client ID in Admin Panel → APIs.',
                style: muted,
              ),
            ),
            if (account.available)
              FilledButton.tonal(onPressed: _busy ? null : _link, child: const Text('Link AniList')),
          ]);
        }
        final name = account.name ?? 'AniList';
        return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Row(children: [
            Expanded(
              child: Text(
                account.expired ? 'Linked as $name, but the sign-in has expired.' : 'Linked as $name.',
                style: theme.textTheme.bodyMedium,
              ),
            ),
            if (account.expired)
              FilledButton.tonal(onPressed: _busy ? null : _link, child: const Text('Reconnect'))
            else
              FilledButton.tonal(onPressed: _busy ? null : _import, child: const Text('Import list')),
            const SizedBox(width: 8),
            TextButton(onPressed: _busy ? null : () => _unlink(name), child: const Text('Unlink')),
          ]),
          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: const Text('Update AniList as I read'),
            subtitle: Text(
              'When you finish a chapter, raise your progress on AniList. Only series already '
              'on your AniList list, or that you turn it on for, are updated.',
              style: muted,
            ),
            value: account.autoSync,
            onChanged: _busy || account.expired ? null : (v) => _run(() => _api.setAutoSync(v)),
          ),
        ]);
      },
    );

    return Card(
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 12, 16, 8),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(widget.source.name, style: theme.textTheme.titleSmall),
            const SizedBox(height: 8),
            body,
          ],
        ),
      ),
    );
  }
}
