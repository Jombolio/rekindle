import 'package:flutter_test/flutter_test.dart';
import 'package:rekindle/core/api/anilist_api.dart';

void main() {
  test('an import plan reads matched, suggested and missing series', () {
    final plan = AniListImportPlan.fromJson({
      'state': 'ok',
      'scoreFormat': 'POINT_10',
      'matched': [
        {
          'seriesId': 'a',
          'seriesTitle': 'Berserk',
          'path': 'Berserk',
          'libraryName': 'Manga',
          'libraryType': 'manga',
          'matchedBy': 'metadata',
          'anilist': {'id': 30002, 'title': 'Berserk', 'kind': 'manga', 'chapters': null, 'volumes': 42},
          'entry': {'status': 'CURRENT', 'score': 90, 'progress': 120, 'progressVolumes': 0},
          'local': {'chapters': 100, 'volumes': null, 'hasBareNumbers': false},
          'archives': 140,
          'finished': 100,
          'toMark': 20,
        },
      ],
      'suggested': [
        {
          'seriesId': 'b',
          'seriesTitle': 'Overlord (Light Novel)',
          'libraryName': 'Books',
          'libraryType': 'book',
          'matchedBy': 'suggested',
          'anilist': {'id': 1, 'title': 'Overlord', 'kind': 'light_novel'},
          'entry': {'status': 'CURRENT', 'score': 0, 'progress': 0, 'progressVolumes': 3},
          'local': <String, dynamic>{},
          'archives': 16,
          'finished': 0,
          'toMark': 3,
        },
      ],
      'notInLibrary': [
        {
          'anilist': {'id': 2, 'title': 'Solo Leveling', 'kind': 'manhwa'},
          'entry': {'status': 'PLANNING', 'score': 0, 'progress': 0, 'progressVolumes': 0},
        },
      ],
    });

    expect(plan.isOk, isTrue);
    expect(plan.matched.single.toMark, 20);
    expect(plan.matched.single.media.volumes, 42);
    final suggestion = plan.suggested.single;
    expect(suggestion.isSuggested, isTrue);
    expect(suggestion.media.isNovel, isTrue);
    expect(suggestion.confirmed().matchedBy, 'confirmed');
    expect(suggestion.confirmed().toMark, 3);
    expect(aniListKindLabel(plan.notInLibrary.single.media.kind), 'Manhwa');
    expect(plan.notInLibrary.single.entry?.status, 'PLANNING');
  });

  test('a plan that is not ok has no rows', () {
    final plan = AniListImportPlan.fromJson({'state': 'expired'});
    expect(plan.isOk, isFalse);
    expect(plan.matched, isEmpty);
    expect(plan.suggested, isEmpty);
    expect(plan.notInLibrary, isEmpty);
  });

  test('a series reads its library type and how it was matched', () {
    final s = AniListSeries.fromJson({
      'state': 'no_match',
      'seriesId': 'x',
      'seriesTitle': 'Mushoku Tensei',
      'libraryType': 'book',
    });
    expect(s.isBooks, isTrue);
    expect(s.seriesTitle, 'Mushoku Tensei');
    expect(s.isConfirmedMatch, isFalse);
  });

  test('kinds have readers\' names', () {
    expect(aniListKindLabel('light_novel'), 'Light novel');
    expect(aniListKindLabel('one_shot'), 'One-shot');
    expect(aniListKindLabel('manhua'), 'Manhua');
    expect(aniListKindLabel('manga'), 'Manga');
  });
}
