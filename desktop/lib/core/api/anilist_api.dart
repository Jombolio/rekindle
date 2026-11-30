import 'package:dio/dio.dart';

import 'api_client.dart';

/// The signed-in user's AniList account on one Rekindle server.
class AniListAccount {
  /// The server has an AniList client id, so accounts can be linked.
  final bool available;
  final String? authorizeUrl;
  final bool linked;
  final String? name;
  final String? avatarUrl;
  final String? scoreFormat;
  final bool expired;
  final bool autoSync;

  const AniListAccount({
    required this.available,
    this.authorizeUrl,
    required this.linked,
    this.name,
    this.avatarUrl,
    this.scoreFormat,
    required this.expired,
    required this.autoSync,
  });

  factory AniListAccount.fromJson(Map<String, dynamic> j) => AniListAccount(
        available: j['available'] as bool? ?? false,
        authorizeUrl: j['authorizeUrl'] as String?,
        linked: j['linked'] as bool? ?? false,
        name: j['name'] as String?,
        avatarUrl: j['avatarUrl'] as String?,
        scoreFormat: j['scoreFormat'] as String?,
        expired: j['expired'] as bool? ?? false,
        autoSync: j['autoSync'] as bool? ?? false,
      );
}

/// The user's AniList list entry for a series.
class AniListEntry {
  final String status;

  /// 0 to 100 whatever the user's score format; 0 is no score.
  final int score;
  final int progress;
  final int progressVolumes;

  const AniListEntry({
    required this.status,
    required this.score,
    required this.progress,
    required this.progressVolumes,
  });

  factory AniListEntry.fromJson(Map<String, dynamic> j) => AniListEntry(
        status: j['status'] as String? ?? 'CURRENT',
        score: j['score'] as int? ?? 0,
        progress: j['progress'] as int? ?? 0,
        progressVolumes: j['progressVolumes'] as int? ?? 0,
      );
}

/// A series on AniList: manga, manhwa, manhua, a one-shot or a light novel.
class AniListMediaInfo {
  final int id;
  final String title;
  final String? siteUrl;
  final String? coverUrl;
  final int? chapters;
  final int? volumes;

  /// AniList's publishing status, such as "RELEASING" or "FINISHED".
  final String? status;

  /// "manga", "manhwa", "manhua", "one_shot" or "light_novel".
  final String kind;

  const AniListMediaInfo({
    required this.id,
    required this.title,
    this.siteUrl,
    this.coverUrl,
    this.chapters,
    this.volumes,
    this.status,
    this.kind = 'manga',
  });

  factory AniListMediaInfo.fromJson(Map<String, dynamic> j) => AniListMediaInfo(
        id: j['id'] as int? ?? 0,
        title: j['title'] as String? ?? '',
        siteUrl: j['siteUrl'] as String?,
        coverUrl: j['coverUrl'] as String?,
        chapters: j['chapters'] as int?,
        volumes: j['volumes'] as int?,
        status: j['status'] as String?,
        kind: j['kind'] as String? ?? 'manga',
      );

  bool get isNovel => kind == 'light_novel';
}

/// What readers call a kind of series.
String aniListKindLabel(String kind) => switch (kind) {
      'light_novel' => 'Light novel',
      'one_shot' => 'One-shot',
      'manhwa' => 'Manhwa',
      'manhua' => 'Manhua',
      _ => 'Manga',
    };

/// An AniList series with the user's entry for it, if they have one.
class AniListListItem {
  final AniListMediaInfo media;
  final AniListEntry? entry;
  const AniListListItem(this.media, this.entry);

  factory AniListListItem.fromJson(Map<String, dynamic> j) {
    final entry = j['entry'] as Map<String, dynamic>?;
    return AniListListItem(
      AniListMediaInfo.fromJson(j['anilist'] as Map<String, dynamic>? ?? const {}),
      entry == null ? null : AniListEntry.fromJson(entry),
    );
  }
}

/// A library folder and the entry on the user's AniList list it is.
class AniListImportRow {
  final String seriesId;
  final String seriesTitle;
  final String path;
  final String libraryName;
  final String libraryType;

  /// "confirmed", "metadata" or, not confirmed yet, "suggested".
  final String matchedBy;
  final AniListMediaInfo media;
  final AniListEntry entry;
  final int? readChapters;
  final int? readVolumes;

  /// Tracked files in the folder, and how many of them are finished.
  final int archives;
  final int finished;

  /// Files importing would mark as read.
  final int toMark;

  const AniListImportRow({
    required this.seriesId,
    required this.seriesTitle,
    required this.path,
    required this.libraryName,
    required this.libraryType,
    required this.matchedBy,
    required this.media,
    required this.entry,
    this.readChapters,
    this.readVolumes,
    required this.archives,
    required this.finished,
    required this.toMark,
  });

  bool get isSuggested => matchedBy == 'suggested';

  factory AniListImportRow.fromJson(Map<String, dynamic> j) {
    final local = j['local'] as Map<String, dynamic>?;
    return AniListImportRow(
      seriesId: j['seriesId'] as String,
      seriesTitle: j['seriesTitle'] as String? ?? '',
      path: j['path'] as String? ?? '',
      libraryName: j['libraryName'] as String? ?? '',
      libraryType: j['libraryType'] as String? ?? '',
      matchedBy: j['matchedBy'] as String? ?? 'metadata',
      media: AniListMediaInfo.fromJson(j['anilist'] as Map<String, dynamic>? ?? const {}),
      entry: AniListEntry.fromJson(j['entry'] as Map<String, dynamic>? ?? const {}),
      readChapters: local?['chapters'] as int?,
      readVolumes: local?['volumes'] as int?,
      archives: j['archives'] as int? ?? 0,
      finished: j['finished'] as int? ?? 0,
      toMark: j['toMark'] as int? ?? 0,
    );
  }

  /// The same row once the user has confirmed the match.
  AniListImportRow confirmed() => AniListImportRow(
        seriesId: seriesId,
        seriesTitle: seriesTitle,
        path: path,
        libraryName: libraryName,
        libraryType: libraryType,
        matchedBy: 'confirmed',
        media: media,
        entry: entry,
        readChapters: readChapters,
        readVolumes: readVolumes,
        archives: archives,
        finished: finished,
        toMark: toMark,
      );
}

/// What importing the user's AniList list would do.
class AniListImportPlan {
  /// "ok", "not_linked", "expired" or "unavailable".
  final String state;
  final String? error;
  final String? scoreFormat;
  final List<AniListImportRow> matched;
  final List<AniListImportRow> suggested;
  final List<AniListListItem> notInLibrary;

  const AniListImportPlan({
    required this.state,
    this.error,
    this.scoreFormat,
    this.matched = const [],
    this.suggested = const [],
    this.notInLibrary = const [],
  });

  bool get isOk => state == 'ok';

  factory AniListImportPlan.fromJson(Map<String, dynamic> j) => AniListImportPlan(
        state: j['state'] as String? ?? 'unavailable',
        error: j['error'] as String?,
        scoreFormat: j['scoreFormat'] as String?,
        matched: _rows(j['matched']),
        suggested: _rows(j['suggested']),
        notInLibrary: [
          for (final item in (j['notInLibrary'] as List? ?? const []))
            AniListListItem.fromJson(item as Map<String, dynamic>),
        ],
      );

  static List<AniListImportRow> _rows(Object? list) => [
        for (final row in (list as List? ?? const [])) AniListImportRow.fromJson(row as Map<String, dynamic>),
      ];
}

/// What the series screen shows about a series on AniList.
class AniListSeries {
  /// "ok", "not_linked", "expired", "not_manga", "no_match" or "unavailable".
  final String state;
  final String? error;
  final String? seriesId;

  /// The folder's own name, and its library's type ("manga" or "book").
  final String? seriesTitle;
  final String? libraryType;

  /// "confirmed" when the user matched the folder themselves, else "metadata".
  final String? matchedBy;
  final int? anilistId;
  final String? title;
  final String? kind;
  final String? siteUrl;
  final int? totalChapters;
  final int? totalVolumes;
  final AniListEntry? entry;
  final String? scoreFormat;

  /// What the user has finished in Rekindle, as AniList counts it.
  final int? readChapters;
  final int? readVolumes;

  /// Some file names have a number that could be a volume or a chapter, and
  /// the user hasn't said which.
  final bool hasBareNumbers;

  /// The account-wide switch for updating AniList from reading.
  final bool accountAutoSync;

  /// The user's choice for this series; null until they make one.
  final bool? autoSync;

  /// "volume" or "chapter": what bare numbers in file names count as.
  final String? numberKind;

  const AniListSeries({
    required this.state,
    this.error,
    this.seriesId,
    this.seriesTitle,
    this.libraryType,
    this.matchedBy,
    this.anilistId,
    this.title,
    this.kind,
    this.siteUrl,
    this.totalChapters,
    this.totalVolumes,
    this.entry,
    this.scoreFormat,
    this.readChapters,
    this.readVolumes,
    this.hasBareNumbers = false,
    this.accountAutoSync = false,
    this.autoSync,
    this.numberKind,
  });

  bool get isOk => state == 'ok';

  bool get isBooks => libraryType == 'book' || libraryType == 'books';

  bool get isConfirmedMatch => matchedBy == 'confirmed';

  /// Whether reading this series updates AniList: the user's choice, or, until
  /// they make one, whether the series is already on their list.
  bool get syncsAutomatically => accountAutoSync && (autoSync ?? entry != null);

  factory AniListSeries.fromJson(Map<String, dynamic> j) {
    final anilist = j['anilist'] as Map<String, dynamic>?;
    final local = j['local'] as Map<String, dynamic>?;
    final entry = j['entry'] as Map<String, dynamic>?;
    return AniListSeries(
      state: j['state'] as String? ?? 'unavailable',
      error: j['error'] as String?,
      seriesId: j['seriesId'] as String?,
      seriesTitle: j['seriesTitle'] as String?,
      libraryType: j['libraryType'] as String?,
      matchedBy: j['matchedBy'] as String?,
      anilistId: anilist?['id'] as int?,
      title: anilist?['title'] as String?,
      kind: anilist?['kind'] as String?,
      siteUrl: anilist?['siteUrl'] as String?,
      totalChapters: anilist?['chapters'] as int?,
      totalVolumes: anilist?['volumes'] as int?,
      entry: entry == null ? null : AniListEntry.fromJson(entry),
      scoreFormat: j['scoreFormat'] as String?,
      readChapters: local?['chapters'] as int?,
      readVolumes: local?['volumes'] as int?,
      hasBareNumbers: local?['hasBareNumbers'] as bool? ?? false,
      accountAutoSync: j['accountAutoSync'] as bool? ?? false,
      autoSync: j['autoSync'] as bool?,
      numberKind: j['numberKind'] as String?,
    );
  }
}

class AniListApi {
  const AniListApi(this._client);
  final ApiClient _client;

  /// The account, or null when the server predates AniList linking.
  Future<AniListAccount?> getAccount() async {
    try {
      final resp = await _client.dio.get('api/anilist/account');
      return AniListAccount.fromJson(resp.data as Map<String, dynamic>);
    } on DioException catch (e) {
      if (e.response?.statusCode == 404) return null;
      rethrow;
    }
  }

  /// Links the account whose token (or the AniList address showing it) the
  /// user pasted. Throws [AniListApiException] with the server's reason.
  Future<AniListAccount> link(String pasted) => _call(() async {
        final resp = await _client.dio.put('api/anilist/account', data: {'token': pasted});
        return AniListAccount.fromJson(resp.data as Map<String, dynamic>);
      });

  Future<AniListAccount> unlink() => _call(() async {
        final resp = await _client.dio.delete('api/anilist/account');
        return AniListAccount.fromJson(resp.data as Map<String, dynamic>);
      });

  Future<AniListAccount> setAutoSync(bool autoSync) => _call(() async {
        final resp = await _client.dio.put('api/anilist/account/auto-sync', data: {'autoSync': autoSync});
        return AniListAccount.fromJson(resp.data as Map<String, dynamic>);
      });

  /// The series [mediaId] belongs to, on AniList. Null when the server
  /// predates AniList linking.
  Future<AniListSeries?> getSeries(String mediaId) async {
    try {
      final resp = await _client.dio.get('api/anilist/series/$mediaId');
      return AniListSeries.fromJson(resp.data as Map<String, dynamic>);
    } on DioException catch (e) {
      if (e.response?.statusCode == 404) return null;
      rethrow;
    }
  }

  /// Changes the user's entry. Null fields stay as they are.
  Future<AniListSeries> saveEntry(
    String mediaId, {
    String? status,
    int? score,
    int? progress,
    int? progressVolumes,
  }) =>
      _call(() async {
        final resp = await _client.dio.put('api/anilist/series/$mediaId/entry', data: {
          if (status != null) 'status': status,
          if (score != null) 'score': score,
          if (progress != null) 'progress': progress,
          if (progressVolumes != null) 'progressVolumes': progressVolumes,
        });
        return AniListSeries.fromJson(resp.data as Map<String, dynamic>);
      });

  /// Saves the user's choices for the series. Null leaves a choice as it was;
  /// [clearNumberKind] forgets what bare numbers count as.
  Future<AniListSeries> setChoices(
    String mediaId, {
    bool? autoSync,
    String? numberKind,
    bool clearNumberKind = false,
  }) =>
      _call(() async {
        final resp = await _client.dio.put('api/anilist/series/$mediaId/choices', data: {
          if (autoSync != null) 'autoSync': autoSync,
          if (numberKind != null) 'numberKind': numberKind,
          if (clearNumberKind) 'clearNumberKind': true,
        });
        return AniListSeries.fromJson(resp.data as Map<String, dynamic>);
      });

  /// Matches the folder to the AniList series [anilistId], for this user.
  Future<AniListSeries> setMatch(String mediaId, int anilistId) => _call(() async {
        final resp = await _client.dio.put('api/anilist/series/$mediaId/match', data: {'anilistId': anilistId});
        return AniListSeries.fromJson(resp.data as Map<String, dynamic>);
      });

  /// Forgets the user's match for the folder; its metadata counts again.
  Future<AniListSeries> clearMatch(String mediaId) => _call(() async {
        final resp = await _client.dio.delete('api/anilist/series/$mediaId/match');
        return AniListSeries.fromJson(resp.data as Map<String, dynamic>);
      });

  /// AniList series named like [query]: light novels when [novels], else
  /// manga, manhwa, manhua and one-shots.
  Future<List<AniListListItem>> search(String query, {required bool novels}) => _call(() async {
        final resp = await _client.dio.get('api/anilist/search', queryParameters: {
          'q': query,
          if (novels) 'kind': 'novel',
        });
        final results = (resp.data as Map<String, dynamic>)['results'] as List? ?? const [];
        return [for (final r in results) AniListListItem.fromJson(r as Map<String, dynamic>)];
      });

  /// What importing the user's list would do. Changes nothing.
  Future<AniListImportPlan> getImport() => _call(() async {
        final resp = await _client.dio.get(
          'api/anilist/import',
          // A long list takes AniList a few requests.
          options: Options(receiveTimeout: const Duration(minutes: 2)),
        );
        return AniListImportPlan.fromJson(resp.data as Map<String, dynamic>);
      });

  /// Marks as read what AniList says the user has read, in [seriesIds].
  /// Returns how many files were marked.
  Future<int> applyImport(List<String> seriesIds) => _call(() async {
        final resp = await _client.dio.post(
          'api/anilist/import/apply',
          data: {'seriesIds': seriesIds},
          options: Options(receiveTimeout: const Duration(minutes: 2)),
        );
        return (resp.data as Map<String, dynamic>)['marked'] as int? ?? 0;
      });

  /// Stops suggesting that the folder is [anilistId].
  Future<void> rejectSuggestion(String seriesId, int anilistId) => _call(() async {
        await _client.dio.post('api/anilist/import/reject', data: {'seriesId': seriesId, 'anilistId': anilistId});
      });

  static Future<T> _call<T>(Future<T> Function() call) async {
    try {
      return await call();
    } on DioException catch (e) {
      final data = e.response?.data;
      final message = data is Map && data['error'] is String
          ? data['error'] as String
          : 'Couldn\'t reach the server.';
      final code = data is Map ? data['code'] as String? : null;
      throw AniListApiException(message, code);
    }
  }
}

class AniListApiException implements Exception {
  final String message;

  /// The server's reason, such as "expired" or "not_linked".
  final String? code;
  const AniListApiException(this.message, [this.code]);

  @override
  String toString() => message;
}

/// AniList list statuses, in the order AniList shows them, with Rekindle's
/// names for them.
const aniListStatuses = <(String, String)>[
  ('CURRENT', 'Reading'),
  ('PLANNING', 'Planning'),
  ('COMPLETED', 'Completed'),
  ('REPEATING', 'Rereading'),
  ('PAUSED', 'Paused'),
  ('DROPPED', 'Dropped'),
];

String aniListStatusLabel(String status) =>
    aniListStatuses.where((s) => s.$1 == status).firstOrNull?.$2 ?? status;

/// Scores in the user's own AniList format. AniList stores them 0 to 100.
class AniListScore {
  AniListScore._();

  /// The highest score in [format], and the step between scores.
  static (double max, double step) range(String? format) => switch (format) {
        'POINT_100' => (100, 1),
        'POINT_10_DECIMAL' => (10, 0.5),
        'POINT_5' => (5, 1),
        'POINT_3' => (3, 1),
        _ => (10, 1), // POINT_10
      };

  /// A 0-to-100 score as the user sees it.
  static double fromRaw(int raw, String? format) => switch (format) {
        'POINT_100' => raw.toDouble(),
        'POINT_10_DECIMAL' => (raw / 5).round() / 2, // nearest half
        'POINT_5' => (raw / 20).roundToDouble(),
        'POINT_3' => raw == 0 ? 0 : (raw <= 35 ? 1 : (raw <= 60 ? 2 : 3)),
        _ => (raw / 10).roundToDouble(),
      };

  static int toRaw(double value, String? format) => switch (format) {
        'POINT_100' => value.round(),
        'POINT_5' => (value * 20).round(),
        'POINT_3' => const [0, 35, 60, 85][value.round().clamp(0, 3)],
        _ => (value * 10).round(),
      }.clamp(0, 100);

  static String label(double value, String? format) {
    if (value == 0) return 'No score';
    return switch (format) {
      'POINT_3' => const ['', '☹', '😐', '☺'][value.round().clamp(0, 3)],
      'POINT_5' => '★' * value.round(),
      'POINT_10_DECIMAL' => value.toStringAsFixed(1),
      'POINT_100' => '${value.round()} / 100',
      _ => '${value.round()} / 10',
    };
  }
}
