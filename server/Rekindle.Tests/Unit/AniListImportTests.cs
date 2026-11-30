using FluentAssertions;
using Rekindle.Core.Services;
using Xunit;

namespace Rekindle.Tests.Unit;

public class AniListImportTests
{
    [Theory]
    [InlineData("Overlord (Light Novel)", "overlord")]
    [InlineData("Overlord LN", "overlord")]
    [InlineData("Overlord - Light Novel", "overlord")]
    [InlineData("Re:Zero kara Hajimeru Isekai Seikatsu", "re zero kara hajimeru isekai seikatsu")]
    [InlineData("Pokémon Adventures", "pokemon adventures")]
    [InlineData("[Oshi No Ko]", "oshi no ko")]
    [InlineData("Solo Leveling {Manhwa}", "solo leveling")]
    [InlineData("Kaiju No. 8", "kaiju no 8")]
    [InlineData("Manga", "manga")]
    [InlineData("  ", "")]
    public void Titles_are_compared_without_case_accents_punctuation_or_asides(string title, string expected) =>
        AniListImportService.NormalizeTitle(title).Should().Be(expected);

    [Theory]
    [InlineData("Berserk v03.cbz", 0, 3, true)]
    [InlineData("Berserk v04.cbz", 0, 3, false)]
    [InlineData("Berserk c012.cbz", 12, 0, true)]
    [InlineData("Berserk c012.5.cbz", 12, 0, false)]
    [InlineData("Berserk c010-018.cbz", 17, 0, false)]
    [InlineData("Berserk c010-018.cbz", 18, 0, true)]
    [InlineData("Vol. 02/Berserk c020.cbz", 10, 2, true)]
    [InlineData("Extras.cbz", 100, 100, false)]
    public void An_archive_is_within_what_was_read_by_its_volume_or_chapter(
        string path, int chapters, int volumes, bool expected) =>
        AniListProgress.IsWithin(path, "Berserk", null, chapters, volumes).Should().Be(expected);

    [Theory]
    [InlineData(null, false)]
    [InlineData("volume", true)]
    [InlineData("chapter", false)]
    public void A_bare_number_is_placed_once_the_user_says_what_it_is(string? numberKind, bool expected) =>
        AniListProgress.IsWithin("Berserk 03.cbz", "Berserk", numberKind, 0, 3).Should().Be(expected);

    [Theory]
    [InlineData("MANGA", "JP", "manga")]
    [InlineData("MANGA", "KR", "manhwa")]
    [InlineData("MANGA", "CN", "manhua")]
    [InlineData("MANGA", "TW", "manhua")]
    [InlineData("NOVEL", "JP", "light_novel")]
    [InlineData("NOVEL", "KR", "light_novel")]
    [InlineData("ONE_SHOT", "JP", "one_shot")]
    public void A_series_is_named_by_its_format_and_country(string format, string country, string kind) =>
        new AniListMedia(1, null, "", null, null, null, null, null, null) { Format = format, Country = country }
            .Kind.Should().Be(kind);
}
