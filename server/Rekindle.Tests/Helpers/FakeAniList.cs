using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rekindle.Tests.Helpers;

/// <summary>
/// A stand-in for AniList's GraphQL API: users with tokens, manga, and each
/// user's list entries. Answers the queries <c>AniListClient</c> sends.
/// </summary>
public sealed class FakeAniList : HttpMessageHandler
{
    public sealed record Manga(int Id, int? IdMal, string Title, int? Chapters, int? Volumes, string Status = "RELEASING");

    public sealed class Entry
    {
        public string Status { get; set; } = "CURRENT";
        public int Score { get; set; }
        public int Progress { get; set; }
        public int ProgressVolumes { get; set; }
    }

    private readonly ConcurrentDictionary<string, (long Id, string Name)> _tokens = new();
    private readonly ConcurrentDictionary<int, Manga> _manga = new();
    private readonly ConcurrentDictionary<(long User, int Media), Entry> _entries = new();
    private int _nextUser = 1000;

    /// Every mutation received, in order.
    public ConcurrentQueue<JsonObject> Saves { get; } = new();

    /// Adds a user and returns a token for them, shaped like AniList's (a JWT).
    public (string Token, long Id) AddUser(string name, DateTimeOffset? expires = null)
    {
        var id = Interlocked.Increment(ref _nextUser);
        var exp = (expires ?? DateTimeOffset.UtcNow.AddYears(1)).ToUnixTimeSeconds();
        var token = $"{B64("{\"alg\":\"RS256\",\"typ\":\"JWT\"}")}.{B64($"{{\"sub\":\"{id}\",\"exp\":{exp}}}")}.{B64(Guid.NewGuid().ToString())}";
        _tokens[token] = (id, name);
        return (token, id);
    }

    /// AniList no longer accepts the token, as when the user revokes it.
    public void Revoke(string token) => _tokens.TryRemove(token, out _);

    public void AddManga(Manga manga) => _manga[manga.Id] = manga;

    public Entry? GetEntry(long userId, int mediaId) => _entries.TryGetValue((userId, mediaId), out var e) ? e : null;

    public void SetEntry(long userId, int mediaId, Entry entry) => _entries[(userId, mediaId)] = entry;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
        var query = body["query"]!.GetValue<string>();
        var vars = body["variables"] as JsonObject ?? new JsonObject();

        (long Id, string Name)? viewer = null;
        if (request.Headers.Authorization?.Parameter is { } token)
        {
            if (!_tokens.TryGetValue(token, out var v))
                return Json(HttpStatusCode.BadRequest, new JsonObject
                {
                    ["errors"] = new JsonArray(new JsonObject { ["message"] = "Invalid token", ["status"] = 400 }),
                    ["data"] = null,
                });
            viewer = v;
        }

        if (query.Contains("Viewer"))
        {
            if (viewer is not { } me) return Json(HttpStatusCode.Unauthorized, Error("Unauthorized."));
            return Data(new JsonObject
            {
                ["Viewer"] = new JsonObject
                {
                    ["id"] = me.Id,
                    ["name"] = me.Name,
                    ["avatar"] = new JsonObject { ["medium"] = "https://example.test/a.png" },
                    ["mediaListOptions"] = new JsonObject { ["scoreFormat"] = "POINT_10" },
                },
            });
        }

        if (query.Contains("SaveMediaListEntry"))
        {
            if (viewer is not { } me) return Json(HttpStatusCode.Unauthorized, Error("Unauthorized."));
            Saves.Enqueue((JsonObject)vars.DeepClone());
            var mediaId = vars["mediaId"]!.GetValue<int>();
            var entry = _entries.GetOrAdd((me.Id, mediaId), _ => new Entry());
            if (vars["status"] is { } s) entry.Status = s.GetValue<string>();
            if (vars["scoreRaw"] is { } sc) entry.Score = sc.GetValue<int>();
            if (vars["progress"] is { } p) entry.Progress = p.GetValue<int>();
            if (vars["progressVolumes"] is { } pv) entry.ProgressVolumes = pv.GetValue<int>();
            return Data(new JsonObject { ["SaveMediaListEntry"] = EntryJson(entry) });
        }

        if (vars["idMal"] is { } idMal)
        {
            var found = _manga.Values.FirstOrDefault(m => m.IdMal == idMal.GetValue<int>());
            return found is null
                ? Json(HttpStatusCode.NotFound, Error("Not Found."))
                : Data(new JsonObject { ["Media"] = new JsonObject { ["id"] = found.Id } });
        }

        if (vars["id"] is { } idNode && _manga.TryGetValue(idNode.GetValue<int>(), out var manga))
        {
            var entry = viewer is { } me ? GetEntry(me.Id, manga.Id) : null;
            return Data(new JsonObject
            {
                ["Media"] = new JsonObject
                {
                    ["id"] = manga.Id,
                    ["idMal"] = manga.IdMal,
                    ["siteUrl"] = $"https://anilist.co/manga/{manga.Id}",
                    ["chapters"] = manga.Chapters,
                    ["volumes"] = manga.Volumes,
                    ["status"] = manga.Status,
                    ["title"] = new JsonObject { ["userPreferred"] = manga.Title },
                    ["coverImage"] = new JsonObject { ["medium"] = null },
                    ["mediaListEntry"] = entry is null ? null : EntryJson(entry),
                },
            });
        }

        return Json(HttpStatusCode.NotFound, Error("Not Found."));
    }

    private static JsonObject EntryJson(Entry e) => new()
    {
        ["status"] = e.Status,
        ["score"] = (double)e.Score,
        ["progress"] = e.Progress,
        ["progressVolumes"] = e.ProgressVolumes,
    };

    private static JsonObject Error(string message) => new()
    {
        ["errors"] = new JsonArray(new JsonObject { ["message"] = message }),
        ["data"] = null,
    };

    private static HttpResponseMessage Data(JsonObject data) =>
        Json(HttpStatusCode.OK, new JsonObject { ["data"] = data });

    private static HttpResponseMessage Json(HttpStatusCode status, JsonNode body) => new(status)
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static string B64(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
