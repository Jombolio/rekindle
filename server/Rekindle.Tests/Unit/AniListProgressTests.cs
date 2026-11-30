using FluentAssertions;
using Rekindle.Core.Services;
using Xunit;
using static Rekindle.Core.Services.AniListProgress;

namespace Rekindle.Tests.Unit;

public class AniListProgressTests
{
    [Theory]
    [InlineData("Berserk v01.cbz", 1d, null)]
    [InlineData("Berserk Vol. 3.cbz", 3d, null)]
    [InlineData("Berserk Volume 12 (2003) [Group].cbz", 12d, null)]
    [InlineData("Berserk c012.cbz", null, 12d)]
    [InlineData("Berserk Ch. 12.5.cbz", null, 12.5d)]
    [InlineData("Berserk Chapter 7.cbz", null, 7d)]
    [InlineData("Berserk #42.cbz", null, 42d)]
    [InlineData("Berserk v02 c010-018.cbz", 2d, 18d)]
    [InlineData("Vol. 04/Berserk c030.cbz", 4d, 30d)]
    public void Marked_numbers_are_read(string path, double? volume, double? chapter)
    {
        var n = Parse(path, "Berserk");

        n.Volume.Should().Be(volume);
        n.Chapter.Should().Be(chapter);
        n.Bare.Should().BeNull();
    }

    [Theory]
    [InlineData("Berserk 001.cbz", "Berserk", 1d)]
    [InlineData("Naruto 001 - Chapter Title.cbz", "Naruto", 1d)]
    [InlineData("Kaiju No. 8 012.cbz", "Kaiju No. 8", 12d)]
    [InlineData("Berserk 05 (2019) [Scans].cbz", "Berserk", 5d)]
    public void A_bare_number_is_kept_apart(string path, string series, double bare)
    {
        var n = Parse(path, series);

        n.Volume.Should().BeNull();
        n.Chapter.Should().BeNull();
        n.Bare.Should().Be(bare);
    }

    [Theory]
    [InlineData("Arc 12.cbz")]          // the c of "Arc" isn't "chapter"
    [InlineData("Spec Ops 3.cbz")]
    [InlineData("Version 2.cbz")]       // nor the v of "Version" a volume
    public void Letters_inside_words_are_not_markers(string path)
    {
        var n = Parse(path, null);

        n.Volume.Should().BeNull();
        n.Chapter.Should().BeNull();
    }

    [Fact]
    public void Chapters_are_the_highest_finished()
    {
        var result = Compute(
        [
            new Archive("Series c001.cbz", true),
            new Archive("Series c002.cbz", true),
            new Archive("Series c004.cbz", true),
            new Archive("Series c010.cbz", false),
        ], "Series", null);

        result.Chapters.Should().Be(4);
        result.Volumes.Should().BeNull();
        result.HasBareNumbers.Should().BeFalse();
    }

    [Fact]
    public void A_volume_counts_once_every_archive_in_it_is_finished()
    {
        var result = Compute(
        [
            new Archive("Vol. 01/Series c001.cbz", true),
            new Archive("Vol. 01/Series c002.cbz", true),
            new Archive("Vol. 02/Series c003.cbz", true),
            new Archive("Vol. 02/Series c004.cbz", false),
        ], "Series", null);

        result.Volumes.Should().Be(1);
        result.Chapters.Should().Be(3);
    }

    [Fact]
    public void Bare_numbers_count_only_once_the_user_says_what_they_are()
    {
        Archive[] archives = [new("Berserk 01.cbz", true), new("Berserk 02.cbz", true)];

        var unknown = Compute(archives, "Berserk", null);
        unknown.Volumes.Should().BeNull();
        unknown.Chapters.Should().BeNull();
        unknown.HasBareNumbers.Should().BeTrue();

        Compute(archives, "Berserk", NumberKind.Volume).Volumes.Should().Be(2);
        Compute(archives, "Berserk", NumberKind.Chapter).Chapters.Should().Be(2);
        Compute(archives, "Berserk", NumberKind.Chapter).HasBareNumbers.Should().BeFalse();
    }

    [Fact]
    public void Nothing_finished_is_nothing_read()
    {
        var result = Compute([new Archive("Series v01.cbz", false)], "Series", null);

        result.Volumes.Should().BeNull();
        result.Chapters.Should().BeNull();
    }
}

public class AniListPlanTests
{
    private static AniListMedia Media(AniListEntry? entry, int? chapters = null, int? volumes = null, string status = "RELEASING") =>
        new(1, null, "Series", null, null, chapters, volumes, status, entry);

    [Fact]
    public void A_listed_series_is_raised_to_what_was_read()
    {
        var change = AniListSyncService.PlanUpdate(
            Media(new AniListEntry("CURRENT", 80, 10, 1)),
            new AniListProgress.Result(Chapters: 14, Volumes: 2, HasBareNumbers: false));

        change.Should().Be(new AniListEntryChange(Status: null, Progress: 14, ProgressVolumes: 2));
    }

    [Fact]
    public void Progress_never_goes_down()
    {
        AniListSyncService.PlanUpdate(
            Media(new AniListEntry("CURRENT", 0, 30, 4)),
            new AniListProgress.Result(Chapters: 12, Volumes: 2, HasBareNumbers: false))
            .Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("PLANNING")]
    [InlineData("PAUSED")]
    [InlineData("DROPPED")]
    public void Reading_more_makes_it_current(string? status)
    {
        var entry = status is null ? null : new AniListEntry(status, 0, 0, 0);

        AniListSyncService.PlanUpdate(Media(entry), new AniListProgress.Result(3, null, false))!
            .Status.Should().Be("CURRENT");
    }

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("REPEATING")]
    public void A_finished_or_reread_series_keeps_its_status(string status)
    {
        AniListSyncService.PlanUpdate(
            Media(new AniListEntry(status, 0, 2, 0), chapters: 100, status: "FINISHED"),
            new AniListProgress.Result(5, null, false))!
            .Status.Should().BeNull();
    }

    [Fact]
    public void Reaching_the_end_of_a_finished_series_completes_it()
    {
        var change = AniListSyncService.PlanUpdate(
            Media(new AniListEntry("CURRENT", 0, 90, 0), chapters: 100, status: "FINISHED"),
            new AniListProgress.Result(100, null, false));

        change!.Status.Should().Be("COMPLETED");
        change.Progress.Should().Be(100);
    }

    [Fact]
    public void Reaching_the_latest_chapter_of_an_ongoing_series_does_not_complete_it()
    {
        AniListSyncService.PlanUpdate(
            Media(new AniListEntry("CURRENT", 0, 90, 0), chapters: 100, status: "RELEASING"),
            new AniListProgress.Result(100, null, false))!
            .Status.Should().BeNull();
    }

    [Fact]
    public void Counts_stop_at_the_series_length()
    {
        AniListSyncService.PlanUpdate(
            Media(new AniListEntry("CURRENT", 0, 10, 0), chapters: 50, volumes: 5),
            new AniListProgress.Result(Chapters: 60, Volumes: 9, HasBareNumbers: false))
            .Should().Be(new AniListEntryChange(Status: null, Progress: 50, ProgressVolumes: 5));
    }
}

public class AniListTokenTests
{
    private const string Jwt =
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjMiLCJleHAiOjE5MjQ5OTIwMDB9.c2lnbmF0dXJlLW5vdC1jaGVja2Vk";

    [Fact]
    public void A_pasted_token_is_taken_as_it_is() =>
        AniListClient.ExtractToken($"  {Jwt}\n").Should().Be(Jwt);

    [Fact]
    public void A_pasted_address_gives_its_token() =>
        AniListClient.ExtractToken($"https://anilist.co/api/v2/oauth/pin#access_token={Jwt}&token_type=Bearer&expires_in=31536000")
            .Should().Be(Jwt);

    [Theory]
    [InlineData("")]
    [InlineData("hello there")]
    [InlineData("short")]
    public void Anything_else_is_no_token(string pasted) =>
        AniListClient.ExtractToken(pasted).Should().BeNull();

    [Fact]
    public void The_expiry_is_read_from_the_token() =>
        // exp 1924992000 = 2031-01-01T00:00:00Z
        AniListClient.ReadExpiry(Jwt).Should().Be(new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc));
}

public class AniListRateLimiterTests
{
    [Fact]
    public void The_budget_is_shared_and_refills_after_the_window()
    {
        var time = new ManualTime(DateTimeOffset.UnixEpoch);
        var limiter = new AniListRateLimiter(2, TimeSpan.FromMinutes(1), time);

        limiter.TryAcquire().Should().BeTrue();
        limiter.TryAcquire().Should().BeTrue();
        limiter.TryAcquire().Should().BeFalse();

        time.Now += TimeSpan.FromMinutes(1);
        limiter.TryAcquire().Should().BeTrue();
    }

    [Fact]
    public void A_pause_stops_requests_until_it_ends()
    {
        var time = new ManualTime(DateTimeOffset.UnixEpoch);
        var limiter = new AniListRateLimiter(10, TimeSpan.FromMinutes(1), time);

        limiter.PauseUntil(time.Now + TimeSpan.FromSeconds(30));
        limiter.TryAcquire().Should().BeFalse();

        time.Now += TimeSpan.FromSeconds(30);
        limiter.TryAcquire().Should().BeTrue();
    }

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
