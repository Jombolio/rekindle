using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rekindle.Core.Models;
using Rekindle.Core.Services;

namespace Rekindle.Server.Controllers;

/// <summary>
/// The signed-in user's own AniList account: linking it, their AniList entry
/// for a manga or light novel series, and importing their AniList list. Open to every permission level, like reading
/// progress: it's the user's own data.
/// </summary>
/// <remarks>
/// These endpoints never answer 401 for an AniList problem: clients take a
/// 401 to mean their Rekindle sign-in ended. A token AniList no longer
/// accepts is reported as <c>state: "expired"</c> or a 409 instead.
/// </remarks>
[ApiController]
[Route("api/anilist")]
[Authorize]
public class AniListController(AniListSyncService sync, AniListImportService import, AniListSyncQueue queue) : ControllerBase
{
    // ── Account ──────────────────────────────────────────────────────────────

    [HttpGet("account")]
    public async Task<IActionResult> GetAccount(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        return Ok(await AccountBodyAsync(await sync.RefreshAccountAsync(userId, ct)));
    }

    /// Links the AniList account whose token is in <c>token</c>: the token
    /// itself, or the address AniList showed it at.
    [HttpPut("account")]
    public async Task<IActionResult> Link([FromBody] LinkRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            return Ok(await AccountBodyAsync(await sync.LinkAsync(userId, req.Token, ct)));
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return BadRequest(new { error = "AniList didn't accept that token. Copy it again from the AniList page and paste all of it." });
        }
        catch (AniListException e)
        {
            return Problem(e);
        }
    }

    [HttpDelete("account")]
    public async Task<IActionResult> Unlink()
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        await sync.UnlinkAsync(userId);
        return Ok(await AccountBodyAsync(null));
    }

    /// Turns sending reading progress to AniList on its own on or off.
    [HttpPut("account/auto-sync")]
    public async Task<IActionResult> SetAutoSync([FromBody] AutoSyncRequest req)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (await sync.GetAccountAsync(userId) is null)
            return Conflict(new { error = "No AniList account is linked.", code = "not_linked" });
        await sync.SetAutoSyncAsync(userId, req.AutoSync);
        return Ok(await AccountBodyAsync(await sync.GetAccountAsync(userId)));
    }

    // ── One series ───────────────────────────────────────────────────────────

    /// <summary>
    /// The user's AniList entry for the series <paramref name="mediaId"/>
    /// belongs to (the folder itself, or one of its chapters), with what
    /// they've read of it here. Always 200 for a known item; <c>state</c>
    /// says whether there is anything to show.
    /// </summary>
    [HttpGet("series/{mediaId}")]
    public async Task<IActionResult> GetSeries(string mediaId, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            return Ok(SeriesBody(await sync.GetSeriesAsync(userId, mediaId, ct)));
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return Ok(new { state = "expired" });
        }
        catch (AniListException e)
        {
            return Ok(new { state = "unavailable", error = e.Message });
        }
    }

    /// Changes the user's AniList entry for the series. Fields left out stay
    /// as they are. <c>score</c> is 0 to 100, whatever the user's score
    /// format; 0 removes it.
    [HttpPut("series/{mediaId}/entry")]
    public async Task<IActionResult> SaveEntry(string mediaId, [FromBody] EntryRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            var result = await sync.SaveEntryAsync(userId, mediaId,
                new AniListEntryChange(req.Status, req.Score, req.Progress, req.ProgressVolumes), ct);
            return result.State == SeriesState.Ok ? Ok(SeriesBody(result)) : StateConflict(result.State);
        }
        catch (ArgumentException e)
        {
            return BadRequest(new { error = e.Message });
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return StateConflict(SeriesState.Expired);
        }
        catch (AniListException e)
        {
            return Problem(e);
        }
    }

    /// <summary>
    /// Saves the user's choices for the series: <c>autoSync</c> (whether
    /// reading it updates AniList on its own) and <c>numberKind</c> (whether
    /// bare numbers in its file names are "volume"s or "chapter"s;
    /// <c>clearNumberKind</c> forgets it). Fields left out stay as they are.
    /// Progress the choices make countable is sent shortly after.
    /// </summary>
    [HttpPut("series/{mediaId}/choices")]
    public async Task<IActionResult> SetChoices(string mediaId, [FromBody] ChoicesRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (await sync.GetAccountAsync(userId) is null)
            return StateConflict(SeriesState.NotLinked);

        SeriesState state;
        try
        {
            state = await sync.SetSeriesChoicesAsync(userId, mediaId, req.AutoSync, req.NumberKind, req.ClearNumberKind);
        }
        catch (ArgumentException e)
        {
            return BadRequest(new { error = e.Message });
        }
        if (state != SeriesState.Ok) return StateConflict(state);

        queue.Enqueue(userId, mediaId);
        return await GetSeries(mediaId, ct);
    }

    /// <summary>
    /// Matches the folder to the AniList series <c>anilistId</c>, for this
    /// user: it then syncs as that series, whatever its metadata says. Light
    /// novels match only folders in book libraries; manga, manhwa and manhua
    /// only folders in manga libraries.
    /// </summary>
    [HttpPut("series/{mediaId}/match")]
    public async Task<IActionResult> SetMatch(string mediaId, [FromBody] MatchRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            var result = await sync.SetMatchAsync(userId, mediaId, req.AnilistId, ct);
            if (result.State is SeriesState.NotLinked or SeriesState.Expired or SeriesState.NotManga)
                return StateConflict(result.State);
            return Ok(SeriesBody(result));
        }
        catch (ArgumentException e)
        {
            return BadRequest(new { error = e.Message });
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return StateConflict(SeriesState.Expired);
        }
        catch (AniListException e)
        {
            return Problem(e);
        }
    }

    /// Forgets the user's match for the folder; its metadata counts again.
    [HttpDelete("series/{mediaId}/match")]
    public async Task<IActionResult> ClearMatch(string mediaId, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            return Ok(SeriesBody(await sync.ClearMatchAsync(userId, mediaId, ct)));
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return Ok(new { state = "expired" });
        }
        catch (AniListException e)
        {
            return Ok(new { state = "unavailable", error = e.Message });
        }
    }

    /// <summary>
    /// AniList series named like <c>q</c>, to match a folder to. <c>kind</c>
    /// "novel" finds light novels; anything else finds manga, manhwa, manhua
    /// and one-shots.
    /// </summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] string? q, [FromQuery] string? kind, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            var (state, results) = await sync.SearchAsync(userId, q ?? "", kind == "novel", ct);
            if (state != SeriesState.Ok) return StateConflict(state);
            return Ok(new { results = results.Select(MediaBody) });
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return StateConflict(SeriesState.Expired);
        }
        catch (AniListException e)
        {
            return Problem(e);
        }
    }

    // ── Importing the list ───────────────────────────────────────────────────

    /// <summary>
    /// What importing the user's AniList list would do: series found in the
    /// libraries (<c>matched</c>), title matches to confirm (<c>suggested</c>),
    /// and entries not found (<c>notInLibrary</c>). Changes nothing. Always
    /// 200; <c>state</c> says whether there is a list to show.
    /// </summary>
    [HttpGet("import")]
    public async Task<IActionResult> GetImport(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        try
        {
            var plan = await import.BuildAsync(userId, ct);
            if (plan.State != SeriesState.Ok) return Ok(new { state = StateName(plan.State) });
            return Ok(new
            {
                state = "ok",
                scoreFormat = plan.Account?.ScoreFormat,
                matched = plan.Matched.Select(ImportBody),
                suggested = plan.Suggested.Select(ImportBody),
                notInLibrary = plan.NotInLibrary.Select(MediaBody),
            });
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return Ok(new { state = "expired" });
        }
        catch (AniListException e)
        {
            return Ok(new { state = "unavailable", error = e.Message });
        }
    }

    /// <summary>
    /// Marks as read what AniList says the user has read, in the matched
    /// series <c>seriesIds</c>. Never removes a read mark, and never changes
    /// AniList. A suggested match has to be confirmed (PUT .../match) first.
    /// </summary>
    [HttpPost("import/apply")]
    public async Task<IActionResult> ApplyImport([FromBody] ImportApplyRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (req.SeriesIds is not { Count: > 0 } ids)
            return BadRequest(new { error = "Choose at least one series." });
        try
        {
            var applied = await import.ApplyAsync(userId, ids, ct);
            if (applied.State != SeriesState.Ok) return StateConflict(applied.State);
            return Ok(new { series = applied.Series, marked = applied.Marked });
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            return StateConflict(SeriesState.Expired);
        }
        catch (AniListException e)
        {
            return Problem(e);
        }
    }

    /// Stops suggesting that the folder <c>seriesId</c> is <c>anilistId</c>.
    [HttpPost("import/reject")]
    public async Task<IActionResult> RejectSuggestion([FromBody] RejectRequest req)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(req.SeriesId)) return BadRequest(new { error = "seriesId is required." });
        await import.RejectAsync(userId, req.SeriesId, req.AnilistId);
        return NoContent();
    }

    // ── Bodies ───────────────────────────────────────────────────────────────

    private async Task<object> AccountBodyAsync(LinkedAccount? account)
    {
        var authorizeUrl = await sync.GetAuthorizeUrlAsync();
        return new
        {
            available = authorizeUrl is not null,
            authorizeUrl,
            linked = account is not null,
            name = account?.ExternalName,
            avatarUrl = account?.AvatarUrl,
            scoreFormat = account?.ScoreFormat,
            expiresAt = account?.ExpiresAt,
            expired = account?.IsExpired(DateTime.UtcNow) ?? false,
            autoSync = account?.AutoSync ?? false,
        };
    }

    private static object SeriesBody(SeriesResult r)
    {
        if (r.State != SeriesState.Ok)
            return new
            {
                state = StateName(r.State),
                seriesId = r.Series?.Id,
                seriesTitle = r.Series?.Title,
                libraryType = r.Library?.Type,
            };

        var remote = r.Remote!;
        return new
        {
            state = "ok",
            seriesId = r.Series!.Id,
            seriesTitle = r.Series.Title,
            libraryType = r.Library?.Type,
            matchedBy = r.MatchedBy,
            anilist = AniListBody(remote),
            entry = EntryBody(remote.Entry),
            scoreFormat = r.Account?.ScoreFormat,
            local = new
            {
                chapters = r.Local?.Chapters,
                volumes = r.Local?.Volumes,
                hasBareNumbers = r.Local?.HasBareNumbers ?? false,
            },
            accountAutoSync = r.Account?.AutoSync ?? false,
            autoSync = r.Sync?.AutoSync,
            numberKind = r.Sync?.NumberKind,
            lastSyncedAt = r.Sync?.LastSyncedAt,
        };
    }

    private static object AniListBody(AniListMedia m) => new
    {
        id = m.Id,
        title = m.Title,
        siteUrl = m.SiteUrl,
        coverUrl = m.CoverUrl,
        chapters = m.Chapters,
        volumes = m.Volumes,
        status = m.Status,
        format = m.Format,
        kind = m.Kind,
    };

    private static object? EntryBody(AniListEntry? e) => e is null
        ? null
        : new { status = e.Status, score = e.Score, progress = e.Progress, progressVolumes = e.ProgressVolumes };

    /// A series on AniList, with the user's entry for it if they have one.
    private static object MediaBody(AniListMedia m) => new { anilist = AniListBody(m), entry = EntryBody(m.Entry) };

    private static object ImportBody(ImportSeries r) => new
    {
        seriesId = r.SeriesId,
        seriesTitle = r.Folder.Title,
        path = r.Folder.RelativePath.Replace('\\', '/'),
        libraryId = r.Library.Id,
        libraryName = r.Library.Name,
        libraryType = r.Library.Type,
        matchedBy = r.MatchedBy,
        anilist = AniListBody(r.Remote),
        entry = EntryBody(r.Remote.Entry),
        local = new { chapters = r.Local.Chapters, volumes = r.Local.Volumes, hasBareNumbers = r.Local.HasBareNumbers },
        archives = r.Archives,
        finished = r.Finished,
        toMark = r.ToMark.Count,
    };

    private static string StateName(SeriesState state) => state switch
    {
        SeriesState.Ok => "ok",
        SeriesState.NotLinked => "not_linked",
        SeriesState.Expired => "expired",
        SeriesState.NotManga => "not_manga",
        SeriesState.NoMatch => "no_match",
        _ => state.ToString().ToLowerInvariant(),
    };

    private IActionResult StateConflict(SeriesState state) => state switch
    {
        SeriesState.NotManga => NotFound(new { error = "This isn't in a manga or book library.", code = StateName(state) }),
        SeriesState.NotLinked => Conflict(new { error = "No AniList account is linked.", code = StateName(state) }),
        SeriesState.Expired => Conflict(new { error = "AniList sign-in expired. Link your account again in Settings.", code = StateName(state) }),
        SeriesState.NoMatch => Conflict(new { error = "This series has no AniList match.", code = StateName(state) }),
        _ => Conflict(new { error = "Unexpected state.", code = StateName(state) }),
    };

    private ObjectResult Problem(AniListException e) => StatusCode(
        e.Error == AniListError.Rejected ? StatusCodes.Status400BadRequest : StatusCodes.Status503ServiceUnavailable,
        new { error = e.Message, code = e.Error.ToString().ToLowerInvariant() });

    private string? GetUserId() =>
        User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
}

public record LinkRequest(string? Token);
public record AutoSyncRequest(bool AutoSync);
public record EntryRequest(string? Status, int? Score, int? Progress, int? ProgressVolumes);
public record ChoicesRequest(bool? AutoSync, string? NumberKind, bool ClearNumberKind = false);
public record MatchRequest(int AnilistId);
public record ImportApplyRequest(List<string>? SeriesIds);
public record RejectRequest(string? SeriesId, int AnilistId);
