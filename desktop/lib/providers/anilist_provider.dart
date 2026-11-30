import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api/anilist_api.dart';
import 'auth_provider.dart';
import 'sources_provider.dart';

/// The active server's view of a series on AniList. Null when the server
/// predates AniList linking.
final aniListSeriesProvider =
    FutureProvider.autoDispose.family<AniListSeries?, String>((ref, mediaId) async {
  final client = ref.watch(apiClientProvider);
  return AniListApi(client).getSeries(mediaId);
});

/// The signed-in user's AniList account on one server. Null when the server
/// predates AniList linking.
final aniListAccountProvider =
    FutureProvider.autoDispose.family<AniListAccount?, String>((ref, sourceId) async {
  final sources = ref.watch(sourcesProvider);
  final source = sources.where((s) => s.id == sourceId).firstOrNull;
  if (source == null || source.token == null) return null;
  final client = clientForSource(ref.read(sourcesProvider.notifier), source);
  return AniListApi(client).getAccount();
});
