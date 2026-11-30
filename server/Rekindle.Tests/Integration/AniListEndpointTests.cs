using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Rekindle.Core.Models;
using Rekindle.Core.Repositories;
using Rekindle.Core.Services;
using Rekindle.Tests.Helpers;
using Xunit;

namespace Rekindle.Tests.Integration;

/// A server whose AniList is <see cref="FakeAniList"/>, and whose sync worker
/// doesn't wait long before sending.
public sealed class AniListWebApplicationFactory : TestWebApplicationFactory
{
    public FakeAniList AniList { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        AniListSyncWorker.GatherDelay = TimeSpan.FromMilliseconds(50);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AniListClient>();
            services.AddSingleton(new AniListClient(
                new HttpClient(AniList), new AniListRateLimiter(1000), NullLogger<AniListClient>.Instance));
        });
    }
}

public class AniListEndpointTests : IClassFixture<AniListWebApplicationFactory>, IAsyncLifetime
{
    private readonly AniListWebApplicationFactory _factory;
    private readonly HttpClient _admin;
    private FakeAniList AniList => _factory.AniList;

    public AniListEndpointTests(AniListWebApplicationFactory factory)
    {
        _factory = factory;
        _admin = factory.CreateClient();
        _admin.SetBearerToken(factory.AdminToken);
    }

    public async ValueTask InitializeAsync() =>
        (await _admin.PutAsJsonAsync("/api/admin/metadata/config", new { anilistClientId = "12345" }))
            .EnsureSuccessStatusCode();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ── Account ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_user_links_and_unlinks_their_account()
    {
        var user = await ClientAtLevelAsync(1);
        var (token, _) = AniList.AddUser("Reader");

        var before = await AccountAsync(user);
        before.GetProperty("available").GetBoolean().Should().BeTrue();
        before.GetProperty("linked").GetBoolean().Should().BeFalse();
        before.GetProperty("authorizeUrl").GetString().Should()
            .Be("https://anilist.co/api/v2/oauth/authorize?client_id=12345&response_type=token");

        // Pasting the whole address AniList showed works too.
        var link = await user.PutAsJsonAsync("/api/anilist/account",
            new { token = $"https://anilist.co/api/v2/oauth/pin#access_token={token}&token_type=Bearer" });
        link.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await link.Content.ReadAsStringAsync();
        raw.Should().NotContain(token, "the token never goes back to clients");

        var linked = await AccountAsync(user);
        linked.GetProperty("linked").GetBoolean().Should().BeTrue();
        linked.GetProperty("name").GetString().Should().Be("Reader");
        linked.GetProperty("scoreFormat").GetString().Should().Be("POINT_10");
        linked.GetProperty("autoSync").GetBoolean().Should().BeTrue();
        linked.GetProperty("expired").GetBoolean().Should().BeFalse();

        (await user.DeleteAsync("/api/anilist/account")).EnsureSuccessStatusCode();
        (await AccountAsync(user)).GetProperty("linked").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_token_anilist_refuses_is_not_linked()
    {
        var user = await ClientAtLevelAsync(1);

        var resp = await user.PutAsJsonAsync("/api/anilist/account",
            new { token = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.bm90LWEtcmVhbC10b2tlbg" });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await AccountAsync(user)).GetProperty("linked").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task The_token_is_stored_encrypted()
    {
        var (user, userId, token, _) = await LinkedUserAsync();

        using var scope = _factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<LinkedAccountRepository>()
            .GetAsync(userId, LinkedAccount.AniList);
        stored!.AccessToken.Should().NotBe(token).And.NotContain(token);
        scope.ServiceProvider.GetRequiredService<ISecretProtector>().Unprotect(stored.AccessToken).Should().Be(token);
        _ = user;
    }

    [Fact]
    public async Task A_revoked_token_shows_as_expired_and_never_as_401()
    {
        var (user, _, token, _) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9001, chapters: 3);
        AniList.Revoke(token);

        var resp = await user.GetAsync($"/api/anilist/series/{series.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, "a 401 would sign the user out of Rekindle");
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().Should().Be("expired");

        (await AccountAsync(user)).GetProperty("expired").GetBoolean().Should().BeTrue();
        (await user.PutAsJsonAsync($"/api/anilist/series/{series.Id}/entry", new { score = 50 }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ── One series ───────────────────────────────────────────────────────────

    [Fact]
    public async Task The_series_shows_the_entry_and_what_was_read_here()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9101, chapters: 4);
        AniList.SetEntry(aniUser, 9101, new FakeAniList.Entry { Status = "CURRENT", Score = 70, Progress = 1 });
        await FinishAsync(user, series.Chapters[0]);
        await FinishAsync(user, series.Chapters[1]);

        // Asked for from a chapter: the series is found above it.
        var body = await SeriesBodyAsync(user, series.Chapters[2].Id);

        body.GetProperty("state").GetString().Should().Be("ok");
        body.GetProperty("seriesId").GetString().Should().Be(series.Id);
        body.GetProperty("anilist").GetProperty("id").GetInt32().Should().Be(9101);
        body.GetProperty("entry").GetProperty("score").GetInt32().Should().Be(70);
        body.GetProperty("local").GetProperty("chapters").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Saving_by_hand_changes_the_entry()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9201, chapters: 1);

        var resp = await user.PutAsJsonAsync($"/api/anilist/series/{series.Id}/entry",
            new { status = "PLANNING", score = 85 });
        resp.EnsureSuccessStatusCode();

        var entry = AniList.GetEntry(aniUser, 9201)!;
        entry.Status.Should().Be("PLANNING");
        entry.Score.Should().Be(85);
        (await resp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("entry").GetProperty("status").GetString().Should().Be("PLANNING");
    }

    [Theory]
    [InlineData("{\"status\":\"WATCHING\"}")]
    [InlineData("{\"score\":101}")]
    [InlineData("{\"progress\":-1}")]
    public async Task Bad_values_are_refused(string json)
    {
        var (user, _, _, _) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9301, chapters: 1);

        var resp = await user.PutAsync($"/api/anilist/series/{series.Id}/entry",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_series_from_myanimelist_is_found_on_anilist_by_its_mal_id()
    {
        var (user, _, _, _) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9401, chapters: 1, malOnly: true);

        var body = await SeriesBodyAsync(user, series.Id);

        body.GetProperty("state").GetString().Should().Be("ok");
        body.GetProperty("anilist").GetProperty("id").GetInt32().Should().Be(9401);
    }

    [Fact]
    public async Task A_comic_has_nothing_to_show_and_an_unmatched_folder_can_be_matched()
    {
        var (user, _, _, _) = await LinkedUserAsync();
        var comic = await SeriesAsync(anilistId: 9501, chapters: 1, libraryType: "comic");
        var lib = await LibraryAsync("manga");
        var bare = await InsertAsync(lib, "folder", null, "Unscraped", "Unscraped");

        (await SeriesBodyAsync(user, comic.Id)).GetProperty("state").GetString().Should().Be("not_manga");
        var body = await SeriesBodyAsync(user, bare.Id);
        body.GetProperty("state").GetString().Should().Be("no_match");
        body.GetProperty("seriesId").GetString().Should().Be(bare.Id);
        body.GetProperty("seriesTitle").GetString().Should().Be("Unscraped");
        body.GetProperty("libraryType").GetString().Should().Be("manga");
    }

    [Fact]
    public async Task Without_a_linked_account_the_series_says_so()
    {
        var user = await ClientAtLevelAsync(1);
        var series = await SeriesAsync(anilistId: 9601, chapters: 1);

        (await SeriesBodyAsync(user, series.Id)).GetProperty("state").GetString().Should().Be("not_linked");
    }

    // ── Automatic sync ───────────────────────────────────────────────────────

    [Fact]
    public async Task Finishing_a_chapter_of_a_listed_series_raises_its_progress()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9701, chapters: 3);
        AniList.SetEntry(aniUser, 9701, new FakeAniList.Entry { Status = "PLANNING" });

        await FinishAsync(user, series.Chapters[0]);
        await FinishAsync(user, series.Chapters[1]);

        await EventuallyAsync(() => AniList.GetEntry(aniUser, 9701)!.Progress == 2);
        AniList.GetEntry(aniUser, 9701)!.Status.Should().Be("CURRENT");
    }

    [Fact]
    public async Task Marking_read_counts_as_finishing()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9711, chapters: 3);
        AniList.SetEntry(aniUser, 9711, new FakeAniList.Entry());

        (await user.PutAsync($"/api/media/{series.Id}/read-mark", null)).EnsureSuccessStatusCode();

        await EventuallyAsync(() => AniList.GetEntry(aniUser, 9711)!.Progress == 3);
    }

    [Fact]
    public async Task A_series_not_on_the_list_is_left_alone_until_the_user_turns_it_on()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9801, chapters: 2);

        await FinishAsync(user, series.Chapters[0]);
        (await SyncNowAsync(user, series.Id)).Should().BeNull();
        AniList.GetEntry(aniUser, 9801).Should().BeNull();

        (await user.PutAsJsonAsync($"/api/anilist/series/{series.Id}/choices", new { autoSync = true }))
            .EnsureSuccessStatusCode();

        await EventuallyAsync(() => AniList.GetEntry(aniUser, 9801)?.Progress == 1);
    }

    [Fact]
    public async Task Turning_a_series_off_stops_its_sync()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9811, chapters: 2);
        AniList.SetEntry(aniUser, 9811, new FakeAniList.Entry());
        (await user.PutAsJsonAsync($"/api/anilist/series/{series.Id}/choices", new { autoSync = false }))
            .EnsureSuccessStatusCode();

        await FinishAsync(user, series.Chapters[0]);

        (await SyncNowAsync(user, series.Id)).Should().BeNull();
        AniList.GetEntry(aniUser, 9811)!.Progress.Should().Be(0);
    }

    [Fact]
    public async Task Turning_auto_sync_off_for_the_account_stops_all_of_it()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9821, chapters: 2);
        AniList.SetEntry(aniUser, 9821, new FakeAniList.Entry());
        (await user.PutAsJsonAsync("/api/anilist/account/auto-sync", new { autoSync = false })).EnsureSuccessStatusCode();

        await FinishAsync(user, series.Chapters[0]);

        (await SyncNowAsync(user, series.Id)).Should().BeNull();
        AniList.GetEntry(aniUser, 9821)!.Progress.Should().Be(0);
    }

    [Fact]
    public async Task Bare_numbers_count_once_the_user_says_they_are_chapters()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9831, chapters: 2, bareNames: true);
        AniList.SetEntry(aniUser, 9831, new FakeAniList.Entry());
        await FinishAsync(user, series.Chapters[0]);
        await FinishAsync(user, series.Chapters[1]);

        (await SyncNowAsync(user, series.Id)).Should().BeNull();
        (await SeriesBodyAsync(user, series.Id)).GetProperty("local").GetProperty("hasBareNumbers").GetBoolean().Should().BeTrue();

        var resp = await user.PutAsJsonAsync($"/api/anilist/series/{series.Id}/choices", new { numberKind = "chapter" });
        resp.EnsureSuccessStatusCode();
        (await resp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("local").GetProperty("chapters").GetInt32().Should().Be(2);

        await EventuallyAsync(() => AniList.GetEntry(aniUser, 9831)!.Progress == 2);
    }

    [Fact]
    public async Task Progress_on_anilist_is_never_lowered()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var series = await SeriesAsync(anilistId: 9841, chapters: 2);
        AniList.SetEntry(aniUser, 9841, new FakeAniList.Entry { Progress = 40 });

        await FinishAsync(user, series.Chapters[0]);

        (await SyncNowAsync(user, series.Id)).Should().BeNull();
        AniList.GetEntry(aniUser, 9841)!.Progress.Should().Be(40);
    }

    // ── Matching by hand ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_user_finds_and_matches_an_unscraped_folder_and_can_undo_it()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var title = Unique("Dandadan");
        AniList.AddManga(new FakeAniList.Manga(10_101, null, title, 150, 15, Country: "JP"));
        AniList.AddManga(new FakeAniList.Manga(10_102, null, title, null, 10, Format: "NOVEL"));
        var lib = await LibraryAsync("manga");
        var folder = await InsertAsync(lib, "folder", null, title, title);
        var chapter = await InsertAsync(lib, "archive", folder.Id, $"{title} c001", $"{title}/{title} c001.cbz");

        var search = await user.GetFromJsonAsync<JsonElement>($"/api/anilist/search?q={Uri.EscapeDataString(title)}");
        var ids = search.GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("anilist").GetProperty("id").GetInt32()).ToList();
        ids.Should().Equal([10_101], "a manga library is only offered manga, not the light novel");

        var match = await user.PutAsJsonAsync($"/api/anilist/series/{folder.Id}/match", new { anilistId = 10_101 });
        match.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await match.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("state").GetString().Should().Be("ok");
        body.GetProperty("matchedBy").GetString().Should().Be("confirmed");
        body.GetProperty("anilist").GetProperty("kind").GetString().Should().Be("manga");

        // It syncs like any other series now.
        (await user.PutAsJsonAsync($"/api/anilist/series/{folder.Id}/choices", new { autoSync = true })).EnsureSuccessStatusCode();
        await FinishAsync(user, chapter);
        await EventuallyAsync(() => AniList.GetEntry(aniUser, 10_101)?.Progress == 1);

        var cleared = await user.DeleteAsync($"/api/anilist/series/{folder.Id}/match");
        (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().Should().Be("no_match");
    }

    [Fact]
    public async Task A_folder_is_only_matched_to_its_own_kind()
    {
        var (user, _, _, _) = await LinkedUserAsync();
        var title = Unique("Mushoku");
        AniList.AddManga(new FakeAniList.Manga(10_201, null, title, null, null));
        AniList.AddManga(new FakeAniList.Manga(10_202, null, title, null, 26, Format: "NOVEL"));
        var books = await LibraryAsync("book");
        var manga = await LibraryAsync("manga");
        var bookFolder = await InsertAsync(books, "folder", null, title, title);
        var mangaFolder = await InsertAsync(manga, "folder", null, title, title);

        (await user.PutAsJsonAsync($"/api/anilist/series/{bookFolder.Id}/match", new { anilistId = 10_201 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await user.PutAsJsonAsync($"/api/anilist/series/{mangaFolder.Id}/match", new { anilistId = 10_202 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await user.PutAsJsonAsync($"/api/anilist/series/{bookFolder.Id}/match", new { anilistId = 99_999_999 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await user.PutAsJsonAsync($"/api/anilist/series/{bookFolder.Id}/match", new { anilistId = 10_202 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_matched_light_novel_syncs_its_volumes()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        var title = Unique("Overlord");
        AniList.AddManga(new FakeAniList.Manga(10_301, null, title, null, 16, Format: "NOVEL"));
        AniList.SetEntry(aniUser, 10_301, new FakeAniList.Entry { Status = "CURRENT", ProgressVolumes = 1 });
        var books = await LibraryAsync("book");
        var folder = await InsertAsync(books, "folder", null, title, title);
        var v1 = await InsertAsync(books, "archive", folder.Id, $"{title} v01", $"{title}/{title} v01.epub");
        var v2 = await InsertAsync(books, "archive", folder.Id, $"{title} v02", $"{title}/{title} v02.epub");

        // Not synced until the user confirms which series the folder is.
        (await SeriesBodyAsync(user, v1.Id)).GetProperty("state").GetString().Should().Be("no_match");
        (await user.PutAsJsonAsync($"/api/anilist/series/{folder.Id}/match", new { anilistId = 10_301 })).EnsureSuccessStatusCode();

        await FinishAsync(user, v1);
        await FinishAsync(user, v2);

        await EventuallyAsync(() => AniList.GetEntry(aniUser, 10_301)!.ProgressVolumes == 2);
    }

    // ── Importing the list ───────────────────────────────────────────────────

    [Fact]
    public async Task Importing_finds_listed_series_and_marks_only_what_the_user_picks()
    {
        var (user, userId, _, aniUser) = await LinkedUserAsync();
        var reading = await SeriesAsync(anilistId: 11_001, chapters: 5);
        var finished = await SeriesAsync(anilistId: 11_002, chapters: 3, malOnly: true);
        var untouched = await SeriesAsync(anilistId: 11_003, chapters: 2);
        AniList.AddManga(new FakeAniList.Manga(11_004, null, Unique("Elsewhere"), null, null, Country: "KR"));
        AniList.SetEntry(aniUser, 11_001, new FakeAniList.Entry { Status = "CURRENT", Progress = 3 });
        AniList.SetEntry(aniUser, 11_002, new FakeAniList.Entry { Status = "COMPLETED" });
        AniList.SetEntry(aniUser, 11_003, new FakeAniList.Entry { Status = "CURRENT", Progress = 2 });
        AniList.SetEntry(aniUser, 11_004, new FakeAniList.Entry { Status = "PLANNING" });
        await FinishAsync(user, reading.Chapters[0]);

        var plan = await ImportAsync(user);
        plan.GetProperty("state").GetString().Should().Be("ok");
        var matched = plan.GetProperty("matched").EnumerateArray().ToDictionary(r => r.GetProperty("seriesId").GetString()!);
        matched[reading.Id].GetProperty("toMark").GetInt32().Should().Be(2, "chapters 2 and 3; 1 is already finished");
        matched[reading.Id].GetProperty("matchedBy").GetString().Should().Be("metadata");
        matched[finished.Id].GetProperty("toMark").GetInt32().Should().Be(3, "a completed series is read to the end");
        matched[untouched.Id].GetProperty("toMark").GetInt32().Should().Be(2);
        var missing = plan.GetProperty("notInLibrary").EnumerateArray().Single();
        missing.GetProperty("anilist").GetProperty("kind").GetString().Should().Be("manhwa");
        missing.GetProperty("entry").GetProperty("status").GetString().Should().Be("PLANNING");

        var saves = AniList.Saves.Count;
        var apply = await user.PostAsJsonAsync("/api/anilist/import/apply", new { seriesIds = new[] { reading.Id, finished.Id } });
        apply.StatusCode.Should().Be(HttpStatusCode.OK);
        var applied = await apply.Content.ReadFromJsonAsync<JsonElement>();
        applied.GetProperty("series").GetInt32().Should().Be(2);
        applied.GetProperty("marked").GetInt32().Should().Be(5);

        var marks = await ReadMarksAsync(userId);
        marks.Should().Contain([reading.Chapters[1].Id, reading.Chapters[2].Id, .. finished.Chapters.Select(c => c.Id)]);
        marks.Should().NotContain([reading.Chapters[3].Id, reading.Chapters[4].Id, .. untouched.Chapters.Select(c => c.Id)]);

        await Task.Delay(200);
        AniList.Saves.Count.Should().Be(saves, "importing never writes to AniList");

        // Nothing is left to mark once it's applied.
        var again = await ImportAsync(user);
        again.GetProperty("matched").EnumerateArray()
            .Single(r => r.GetProperty("seriesId").GetString() == reading.Id)
            .GetProperty("toMark").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Importing_suggests_title_matches_of_the_right_kind_to_confirm()
    {
        var (user, userId, _, aniUser) = await LinkedUserAsync();
        var title = Unique("Spice and Wolf");
        AniList.AddManga(new FakeAniList.Manga(12_001, null, title, null, 24, Format: "NOVEL", English: title));
        AniList.AddManga(new FakeAniList.Manga(12_002, null, $"Ookami to Koushinryou {title}", null, 16, Synonyms: [title]));
        AniList.SetEntry(aniUser, 12_001, new FakeAniList.Entry { Status = "CURRENT", ProgressVolumes = 2 });
        AniList.SetEntry(aniUser, 12_002, new FakeAniList.Entry { Status = "CURRENT", Progress = 1 });

        var books = await LibraryAsync("book");
        var novels = await InsertAsync(books, "folder", null, $"{title} (Light Novel)", $"{title} (Light Novel)");
        var volumes = new List<Media>();
        for (var i = 1; i <= 3; i++)
            volumes.Add(await InsertAsync(books, "archive", novels.Id, $"{title} Vol. {i}", $"{title} (Light Novel)/{title} Vol. {i}.epub"));
        var manga = await LibraryAsync("manga");
        var comic = await InsertAsync(manga, "folder", null, title, title);
        await InsertAsync(manga, "archive", comic.Id, "c001", $"{title}/c001.cbz");

        var plan = await ImportAsync(user);
        var suggested = plan.GetProperty("suggested").EnumerateArray().ToList();
        suggested.Select(r => (r.GetProperty("seriesId").GetString(), r.GetProperty("anilist").GetProperty("id").GetInt32()))
            .Should().BeEquivalentTo([(novels.Id, 12_001), (comic.Id, 12_002)],
                "the light novel matches the book folder, and the manga matches by its synonym");
        suggested.Single(r => r.GetProperty("seriesId").GetString() == novels.Id)
            .GetProperty("toMark").GetInt32().Should().Be(2);

        // A suggestion isn't applied until it's confirmed.
        var early = await user.PostAsJsonAsync("/api/anilist/import/apply", new { seriesIds = new[] { novels.Id } });
        (await early.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("marked").GetInt32().Should().Be(0);

        (await user.PutAsJsonAsync($"/api/anilist/series/{novels.Id}/match", new { anilistId = 12_001 })).EnsureSuccessStatusCode();
        (await user.PostAsJsonAsync("/api/anilist/import/reject", new { seriesId = comic.Id, anilistId = 12_002 }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var after = await ImportAsync(user);
        after.GetProperty("matched").EnumerateArray()
            .Single(r => r.GetProperty("seriesId").GetString() == novels.Id)
            .GetProperty("matchedBy").GetString().Should().Be("confirmed");
        after.GetProperty("suggested").EnumerateArray().Should().BeEmpty();
        after.GetProperty("notInLibrary").EnumerateArray()
            .Select(r => r.GetProperty("anilist").GetProperty("id").GetInt32()).Should().Equal(12_002);

        (await user.PostAsJsonAsync("/api/anilist/import/apply", new { seriesIds = new[] { novels.Id } })).EnsureSuccessStatusCode();
        (await ReadMarksAsync(userId)).Should().Contain([volumes[0].Id, volumes[1].Id]).And.NotContain(volumes[2].Id);
    }

    [Fact]
    public async Task Importing_reads_a_long_list_in_chunks()
    {
        var (user, _, _, aniUser) = await LinkedUserAsync();
        AniList.ChunkSize = 2;
        try
        {
            for (var i = 0; i < 5; i++)
            {
                AniList.AddManga(new FakeAniList.Manga(13_001 + i, null, Unique("Chunked"), null, null));
                AniList.SetEntry(aniUser, 13_001 + i, new FakeAniList.Entry { Status = "PLANNING" });
            }

            var plan = await ImportAsync(user);

            plan.GetProperty("notInLibrary").EnumerateArray()
                .Select(r => r.GetProperty("anilist").GetProperty("id").GetInt32())
                .Should().BeEquivalentTo(Enumerable.Range(13_001, 5), "every chunk is read, and the custom list adds no repeats");
        }
        finally
        {
            AniList.ChunkSize = 500;
        }
    }

    [Fact]
    public async Task Importing_without_a_working_account_says_so_and_is_never_401()
    {
        var unlinked = await ClientAtLevelAsync(1);
        (await ImportAsync(unlinked)).GetProperty("state").GetString().Should().Be("not_linked");
        (await unlinked.PostAsJsonAsync("/api/anilist/import/apply", new { seriesIds = new[] { "x" } }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var (user, _, token, _) = await LinkedUserAsync();
        AniList.Revoke(token);
        (await ImportAsync(user)).GetProperty("state").GetString().Should().Be("expired");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static string Unique(string name) => $"{name} {Guid.NewGuid():N}"[..(name.Length + 9)];

    private static async Task<JsonElement> ImportAsync(HttpClient client)
    {
        var resp = await client.GetAsync("/api/anilist/import");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<IReadOnlySet<string>> ReadMarksAsync(string userId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReadMarkRepository>().GetAllForUserAsync(userId);
    }

    private sealed record Series(string Id, List<Media> Chapters);

    private async Task<Series> SeriesAsync(
        int anilistId, int chapters, bool malOnly = false, string libraryType = "manga", bool bareNames = false)
    {
        var title = $"Series{Guid.NewGuid():N}"[..14];
        var lib = await LibraryAsync(libraryType);
        var folder = await InsertAsync(lib, "folder", null, title, title);
        var list = new List<Media>();
        for (var i = 1; i <= chapters; i++)
        {
            var name = bareNames ? $"{title} {i:000}" : $"{title} c{i:000}";
            list.Add(await InsertAsync(lib, "archive", folder.Id, name, $"{title}/{name}.cbz"));
        }

        var malId = anilistId + 500_000;
        if (malOnly)
            AniList.AddManga(new FakeAniList.Manga(anilistId, malId, title, null, null));
        else
            AniList.AddManga(new FakeAniList.Manga(anilistId, null, title, null, null));

        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MetadataRepository>().UpsertAsync(new MangaMetadata
        {
            MediaId = folder.Id,
            Title = title,
            AnilistId = malOnly ? null : anilistId,
            MalId = malOnly ? malId : null,
            Source = malOnly ? "mal" : "anilist",
            LastScrapedAt = DateTime.UtcNow,
        });
        return new Series(folder.Id, list);
    }

    private async Task<string> LibraryAsync(string type)
    {
        var root = Path.Combine(Path.GetTempPath(), $"rekindle-anilist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var resp = await _admin.PostAsJsonAsync("/api/libraries", new { name = "AniList", rootPath = root, type });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<IdBody>())!.Id;
    }

    private async Task<Media> InsertAsync(string libraryId, string type, string? parentId, string title, string relativePath)
    {
        var media = new Media
        {
            LibraryId = libraryId,
            Title = title,
            FilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            Format = type == "folder" ? "folder" : "cbz",
            MediaType = type,
            ParentId = parentId,
            PageCount = type == "folder" ? null : 10,
            RelativePath = relativePath,
            AddedAt = DateTime.UtcNow.AddDays(-1),
        };
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MediaRepository>().InsertAsync(media);
        return media;
    }

    private static async Task FinishAsync(HttpClient user, Media chapter) =>
        (await user.PostAsJsonAsync($"/api/media/{chapter.Id}/progress",
            new { currentPage = 9, isCompleted = true, lastReadAt = DateTime.UtcNow.AddSeconds(-1) }))
            .EnsureSuccessStatusCode();

    /// Runs a sync for the user now, as the worker would.
    private async Task<AniListEntryChange?> SyncNowAsync(HttpClient user, string seriesId)
    {
        var me = await user.GetFromJsonAsync<JsonElement>("/api/auth/me");
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AniListSyncService>()
            .SyncSeriesAsync(me.GetProperty("id").GetString()!, seriesId);
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until)
                throw new TimeoutException("AniList wasn't updated in time.");
            await Task.Delay(50);
        }
    }

    private async Task<(HttpClient Client, string UserId, string Token, long AniListUser)> LinkedUserAsync()
    {
        var client = await ClientAtLevelAsync(1);
        var (token, aniUser) = AniList.AddUser("Reader");
        (await client.PutAsJsonAsync("/api/anilist/account", new { token })).EnsureSuccessStatusCode();
        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        return (client, me.GetProperty("id").GetString()!, token, aniUser);
    }

    private static async Task<JsonElement> AccountAsync(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/anilist/account");

    private static async Task<JsonElement> SeriesBodyAsync(HttpClient client, string id)
    {
        var resp = await client.GetAsync($"/api/anilist/series/{id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpClient> ClientAtLevelAsync(int level)
    {
        var username = $"user{Guid.NewGuid():N}";
        const string password = "Password123!";
        (await _admin.PostAsJsonAsync("/api/users", new { username, password, permissionLevel = level }))
            .EnsureSuccessStatusCode();
        // A token straight from the server, not a login: logins are limited
        // to 10 a minute, and these tests make more users than that.
        using var scope = _factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserRepository>().GetByUsernameAsync(username);
        var client = _factory.CreateClient();
        client.SetBearerToken(scope.ServiceProvider.GetRequiredService<AuthService>().GenerateToken(user!));
        return client;
    }

    private record IdBody(string Id);
}
