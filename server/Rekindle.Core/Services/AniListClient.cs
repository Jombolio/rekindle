using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Rekindle.Core.Services;

/// <summary>
/// AniList's API on behalf of a linked user: who they are, their list entry
/// for a series, and changes to it. Metadata search is <see cref="AniListService"/>.
/// Both share one <see cref="AniListRateLimiter"/>.
/// </summary>
public sealed class AniListClient(HttpClient http, AniListRateLimiter limiter, ILogger<AniListClient> logger)
{
    public const string Endpoint = "https://graphql.anilist.co";

    /// How long a request someone is waiting on may wait for the rate limit.
    private static readonly TimeSpan InteractiveWait = TimeSpan.FromSeconds(5);

    private const string ViewerQuery = """
        query {
          Viewer { id name avatar { medium } mediaListOptions { scoreFormat } }
        }
        """;

    private const string MediaFields = """
        id idMal siteUrl chapters volumes status
        title { userPreferred english romaji }
        coverImage { medium }
        mediaListEntry { status score(format: POINT_100) progress progressVolumes }
        """;

    private const string MediaQuery = $$"""
        query ($id: Int) {
          Media(id: $id, type: MANGA) { {{MediaFields}} }
        }
        """;

    private const string MalLookupQuery = """
        query ($idMal: Int) {
          Media(idMal: $idMal, type: MANGA) { id }
        }
        """;

    private const string SaveMutation = """
        mutation ($mediaId: Int, $status: MediaListStatus, $scoreRaw: Int, $progress: Int, $progressVolumes: Int) {
          SaveMediaListEntry(mediaId: $mediaId, status: $status, scoreRaw: $scoreRaw,
                             progress: $progress, progressVolumes: $progressVolumes) {
            status score(format: POINT_100) progress progressVolumes
          }
        }
        """;

    /// The account the token belongs to.
    public async Task<AniListViewer> GetViewerAsync(string token, CancellationToken ct = default)
    {
        var data = await SendAsync(ViewerQuery, null, token, background: false, ct);
        var viewer = data?["Viewer"] ?? throw new AniListException(AniListError.Unauthorized, "AniList didn't say whose token this is.");
        return new AniListViewer(
            viewer["id"]!.GetValue<long>(),
            viewer["name"]?.GetValue<string>() ?? "",
            viewer["avatar"]?["medium"]?.GetValue<string>(),
            viewer["mediaListOptions"]?["scoreFormat"]?.GetValue<string>());
    }

    /// The series, with the user's list entry for it if they have one. Null
    /// when AniList has no manga with that id.
    public async Task<AniListMedia?> GetMediaAsync(string token, int anilistId, bool background, CancellationToken ct = default)
    {
        var data = await SendAsync(MediaQuery, new() { ["id"] = anilistId }, token, background, ct);
        return data?["Media"] is JsonObject media ? ReadMedia(media) : null;
    }

    /// The AniList id of a MyAnimeList manga, or null if AniList has none.
    public async Task<int?> FindByMalIdAsync(int malId, bool background, CancellationToken ct = default)
    {
        var data = await SendAsync(MalLookupQuery, new() { ["idMal"] = malId }, token: null, background, ct);
        return data?["Media"]?["id"]?.GetValue<int>();
    }

    /// Creates or changes the user's entry. Null fields are left as they are.
    public async Task<AniListEntry> SaveEntryAsync(
        string token, int anilistId, AniListEntryChange change, bool background, CancellationToken ct = default)
    {
        var variables = new Dictionary<string, object?> { ["mediaId"] = anilistId };
        // Variables left out leave the field unchanged; an explicit null might not.
        if (change.Status is not null) variables["status"] = change.Status;
        if (change.Score is not null) variables["scoreRaw"] = change.Score;
        if (change.Progress is not null) variables["progress"] = change.Progress;
        if (change.ProgressVolumes is not null) variables["progressVolumes"] = change.ProgressVolumes;

        var data = await SendAsync(SaveMutation, variables, token, background, ct);
        return data?["SaveMediaListEntry"] is JsonObject entry
            ? ReadEntry(entry)
            : throw new AniListException(AniListError.Unavailable, "AniList didn't return the saved entry.");
    }

    /// <summary>
    /// The access token in what the user pasted: the token itself, or the
    /// whole address AniList sent them to, which carries it after
    /// <c>access_token=</c>. Null if there's nothing that looks like one.
    /// </summary>
    public static string? ExtractToken(string? pasted)
    {
        if (string.IsNullOrWhiteSpace(pasted)) return null;
        var text = pasted.Trim();

        var at = text.IndexOf("access_token=", StringComparison.Ordinal);
        if (at >= 0)
        {
            text = text[(at + "access_token=".Length)..];
            var end = text.IndexOfAny(['&', '#', ' ']);
            if (end >= 0) text = text[..end];
            text = Uri.UnescapeDataString(text);
        }

        // AniList tokens are JWTs: long, with no spaces.
        return text.Length >= 20 && !text.Any(char.IsWhiteSpace) ? text : null;
    }

    /// When the token expires, read from its own claims (AniList tokens are
    /// JWTs). Null if it can't be read.
    public static DateTime? ReadExpiry(string token)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(token)) return null;
            var jwt = handler.ReadJwtToken(token);
            return jwt.ValidTo == DateTime.MinValue ? null : DateTime.SpecifyKind(jwt.ValidTo, DateTimeKind.Utc);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static AniListMedia ReadMedia(JsonObject media)
    {
        var title = media["title"];
        return new AniListMedia(
            media["id"]!.GetValue<int>(),
            media["idMal"]?.GetValue<int>(),
            title?["userPreferred"]?.GetValue<string>()
                ?? title?["english"]?.GetValue<string>()
                ?? title?["romaji"]?.GetValue<string>()
                ?? "",
            media["siteUrl"]?.GetValue<string>(),
            media["coverImage"]?["medium"]?.GetValue<string>(),
            media["chapters"]?.GetValue<int>(),
            media["volumes"]?.GetValue<int>(),
            media["status"]?.GetValue<string>(),
            media["mediaListEntry"] is JsonObject entry ? ReadEntry(entry) : null);
    }

    private static AniListEntry ReadEntry(JsonObject entry) => new(
        entry["status"]?.GetValue<string>() ?? "CURRENT",
        // score(format: POINT_100) comes back as a float.
        (int)Math.Round(entry["score"]?.GetValue<double>() ?? 0),
        entry["progress"]?.GetValue<int>() ?? 0,
        entry["progressVolumes"]?.GetValue<int>() ?? 0);

    /// Sends one GraphQL request and returns its "data", or null when AniList
    /// answered "not found".
    private async Task<JsonNode?> SendAsync(
        string query, Dictionary<string, object?>? variables, string? token, bool background, CancellationToken ct)
    {
        await AcquireAsync(background, ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new { query, variables = variables ?? new Dictionary<string, object?>() }),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "AniList request failed");
            throw new AniListException(AniListError.Unavailable, "AniList couldn't be reached.");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
                limiter.PauseUntil(DateTimeOffset.UtcNow + retry);
                throw new AniListException(AniListError.RateLimited, "AniList is busy. Try again in a minute.");
            }

            JsonNode? body = null;
            try
            {
                body = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            }
            catch (JsonException)
            {
                // Not JSON: an outage page. Handled below by the status code.
            }

            var errors = body?["errors"] as JsonArray;
            var message = errors?.FirstOrDefault()?["message"]?.GetValue<string>();

            if (response.StatusCode == HttpStatusCode.Unauthorized
                || (message?.Contains("Invalid token", StringComparison.OrdinalIgnoreCase) ?? false)
                || (message?.Equals("Unauthorized.", StringComparison.OrdinalIgnoreCase) ?? false))
                throw new AniListException(AniListError.Unauthorized, "AniList no longer accepts this account's sign-in.");

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            if (!response.IsSuccessStatusCode || body is null)
            {
                logger.LogWarning("AniList returned {Status}: {Message}", (int)response.StatusCode, message);
                throw response.StatusCode >= HttpStatusCode.InternalServerError || body is null
                    ? new AniListException(AniListError.Unavailable, "AniList isn't working right now.")
                    : new AniListException(AniListError.Rejected, message ?? "AniList refused the request.");
            }

            if (errors is { Count: > 0 } && body["data"] is not JsonObject)
                throw new AniListException(AniListError.Rejected, message ?? "AniList refused the request.");

            return body["data"];
        }
    }

    private async Task AcquireAsync(bool background, CancellationToken ct)
    {
        if (background)
        {
            await limiter.WaitAsync(ct);
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(InteractiveWait);
        try
        {
            await limiter.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AniListException(AniListError.RateLimited, "AniList is busy. Try again in a minute.");
        }
    }
}

public enum AniListError
{
    /// The token is wrong, revoked or expired: the user has to link again.
    Unauthorized,
    /// Too many requests; try later.
    RateLimited,
    /// AniList is down or unreachable.
    Unavailable,
    /// AniList refused the request itself, such as a bad value.
    Rejected,
}

public sealed class AniListException(AniListError error, string message) : Exception(message)
{
    public AniListError Error { get; } = error;
}

public record AniListViewer(long Id, string Name, string? AvatarUrl, string? ScoreFormat);

/// <param name="Score">0 to 100; 0 means no score.</param>
public record AniListEntry(string Status, int Score, int Progress, int ProgressVolumes);

/// Null fields are left as they are.
/// <param name="Score">0 to 100; 0 removes the score.</param>
public record AniListEntryChange(string? Status = null, int? Score = null, int? Progress = null, int? ProgressVolumes = null);

public record AniListMedia(
    int Id,
    int? IdMal,
    string Title,
    string? SiteUrl,
    string? CoverUrl,
    int? Chapters,
    int? Volumes,
    string? Status,
    AniListEntry? Entry);
