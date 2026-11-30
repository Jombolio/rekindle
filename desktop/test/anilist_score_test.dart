import 'package:flutter_test/flutter_test.dart';
import 'package:rekindle/core/api/anilist_api.dart';

void main() {
  group('AniListScore', () {
    test('round-trips each format through AniList\'s 0 to 100', () {
      for (final (format, values) in [
        ('POINT_100', [0.0, 1.0, 73.0, 100.0]),
        ('POINT_10_DECIMAL', [0.0, 0.5, 7.5, 10.0]),
        ('POINT_10', [0.0, 1.0, 8.0, 10.0]),
        ('POINT_5', [0.0, 1.0, 4.0, 5.0]),
        ('POINT_3', [0.0, 1.0, 2.0, 3.0]),
      ]) {
        for (final v in values) {
          final raw = AniListScore.toRaw(v, format);
          expect(raw, inInclusiveRange(0, 100), reason: '$format $v');
          expect(AniListScore.fromRaw(raw, format), v, reason: '$format $v');
        }
      }
    });

    test('a score set elsewhere shows at the nearest step', () {
      expect(AniListScore.fromRaw(87, 'POINT_10'), 9);
      expect(AniListScore.fromRaw(87, 'POINT_10_DECIMAL'), 8.5);
      expect(AniListScore.fromRaw(87, 'POINT_5'), 4);
      expect(AniListScore.fromRaw(87, 'POINT_3'), 3);
      expect(AniListScore.fromRaw(40, 'POINT_3'), 2);
    });

    test('no score reads as no score', () {
      expect(AniListScore.label(0, 'POINT_10'), 'No score');
      expect(AniListScore.label(8, 'POINT_10'), '8 / 10');
    });
  });

  test('a series syncs once chosen, or while it is on the list', () {
    const listed = AniListSeries(
        state: 'ok', accountAutoSync: true, entry: AniListEntry(status: 'CURRENT', score: 0, progress: 0, progressVolumes: 0));
    const unlisted = AniListSeries(state: 'ok', accountAutoSync: true);
    expect(listed.syncsAutomatically, isTrue);
    expect(unlisted.syncsAutomatically, isFalse);
    expect(const AniListSeries(state: 'ok', accountAutoSync: true, autoSync: true).syncsAutomatically, isTrue);
    expect(const AniListSeries(state: 'ok', accountAutoSync: false, autoSync: true).syncsAutomatically, isFalse);
  });
}
