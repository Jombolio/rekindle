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
    public async Task A_comic_or_unmatched_folder_has_nothing_to_show()
    {
        var (user, _, _, _) = await LinkedUserAsync();
        var comic = await SeriesAsync(anilistId: 9501, chapters: 1, libraryType: "comic");
        var lib = await LibraryAsync("manga");
        var bare = await InsertAsync(lib, "folder", null, "Unscraped", "Unscraped");

        (await SeriesBodyAsync(user, comic.Id)).GetProperty("state").GetString().Should().Be("not_manga");
        (await SeriesBodyAsync(user, bare.Id)).GetProperty("state").GetString().Should().Be("not_manga");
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

    // ── Helpers ──────────────────────────────────────────────────────────────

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
