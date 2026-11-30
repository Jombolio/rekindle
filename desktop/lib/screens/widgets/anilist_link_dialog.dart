import 'package:flutter/material.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/anilist_api.dart';
import '../../core/api/api_client.dart';

/// Links an AniList account to the user's account on one Rekindle server.
///
/// AniList shows the user a token once they approve Rekindle; they paste it
/// here. The server checks it with AniList and keeps it, encrypted.
class AniListLinkDialog extends StatefulWidget {
  final ApiClient client;
  const AniListLinkDialog._(this.client);

  /// Shows the dialog. True if an account was linked.
  static Future<bool> show(BuildContext context, ApiClient client) async =>
      await showDialog<bool>(context: context, builder: (_) => AniListLinkDialog._(client)) ?? false;

  @override
  State<AniListLinkDialog> createState() => _AniListLinkDialogState();
}

class _AniListLinkDialogState extends State<AniListLinkDialog> {
  final _token = TextEditingController();
  AniListAccount? _account;
  String? _error;
  bool _loading = true;
  bool _linking = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _token.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    try {
      final account = await AniListApi(widget.client).getAccount();
      if (mounted) setState(() => _account = account);
    } catch (_) {
      if (mounted) setState(() => _error = 'Couldn\'t reach the server.');
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  Future<void> _link() async {
    if (_token.text.trim().isEmpty) return;
    setState(() {
      _linking = true;
      _error = null;
    });
    try {
      await AniListApi(widget.client).link(_token.text);
      if (mounted) Navigator.pop(context, true);
    } on AniListApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _linking = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final muted = theme.textTheme.bodyMedium?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final account = _account;

    final Widget content;
    if (_loading) {
      content = const SizedBox(height: 80, child: Center(child: CircularProgressIndicator()));
    } else if (account == null) {
      content = Text(_error ?? 'This server is too old to link AniList accounts. Ask its administrator to update it.');
    } else if (!account.available || account.authorizeUrl == null) {
      content = const Text(
        'This server can\'t link AniList accounts yet. An administrator needs to add an '
        'AniList client ID in Admin Panel → APIs.',
      );
    } else {
      content = Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            '1. Open AniList, sign in if asked, and approve Rekindle.\n'
            '2. AniList then shows a long token. Copy all of it and paste it below.',
            style: muted,
          ),
          const SizedBox(height: 12),
          OutlinedButton.icon(
            icon: const Icon(Icons.open_in_new, size: 18),
            label: const Text('Open AniList'),
            onPressed: () => launchUrl(Uri.parse(account.authorizeUrl!), mode: LaunchMode.externalApplication),
          ),
          const SizedBox(height: 16),
          TextField(
            controller: _token,
            autofocus: true,
            maxLines: 3,
            minLines: 1,
            enabled: !_linking,
            decoration: InputDecoration(
              labelText: 'Token',
              border: const OutlineInputBorder(),
              errorText: _error,
              errorMaxLines: 3,
            ),
            onSubmitted: (_) => _link(),
          ),
          const SizedBox(height: 8),
          Text(
            'The token lets this server update your AniList list. It\'s kept encrypted and '
            'lasts a year; unlink in Settings → AniList at any time.',
            style: theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.onSurfaceVariant),
          ),
        ],
      );
    }

    final canLink = !_loading && account != null && account.available && account.authorizeUrl != null;
    return AlertDialog(
      title: Text(account?.expired == true ? 'Reconnect AniList' : 'Link AniList'),
      content: SizedBox(width: 460, child: content),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
        if (canLink)
          FilledButton(
            onPressed: _linking ? null : _link,
            child: _linking
                ? const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2))
                : const Text('Link'),
          ),
      ],
    );
  }
}
