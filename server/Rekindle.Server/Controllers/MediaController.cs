using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Rekindle.Server.Authorization;
using Rekindle.Core.Models;
using Rekindle.Core.Repositories;
using Rekindle.Core.Services;

namespace Rekindle.Server.Controllers;

[ApiController]
[Route("api/media")]
[Authorize]
public class MediaController(
    MediaRepository mediaRepository,
    ProgressRepository progressRepository,
    ReadMarkRepository readMarkRepository,
    TrackingIgnoreRepository trackingIgnoreRepository,
    ProgressSummaryService progressSummaryService,
    ArchiveService archiveService,
    BookService bookService,
    AniListSyncQueue aniListSync,
    IOptions<RekindleOptions> options) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetPaged(
        [FromQuery] string libraryId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        if (string.IsNullOrWhiteSpace(libraryId))
            return BadRequest(new { error = "libraryId is required." });

        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);

        var (items, total) = await mediaRepository.GetPagedAsync(libraryId, page, pageSize);

        return Ok(new
        {
            items,
            total,
            page,
            pageSize,
            totalPages = (int)Math.Ceiling(total / (double)pageSize)
        });
    }

    /// Searches folders (directories/subdirectories) by title across a library.
    /// Archives and individual chapters are never returned.
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string libraryId,
        [FromQuery] string q)
    {
        if (string.IsNullOrWhiteSpace(libraryId) || string.IsNullOrWhiteSpace(q))
            return BadRequest(new { error = "libraryId and q are required." });

        var folders = await mediaRepository.SearchFoldersAsync(libraryId, q.Trim());
        return Ok(folders);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        return media is null ? NotFound() : Ok(media);
    }

    [HttpGet("{id}/pagecount")]
    public async Task<IActionResult> GetPageCount(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null) return NotFound();

        // A text book's "pages" are its chapters. Its images aren't pages, and
        // extracting them as if they were recorded the wrong total.
        if (BookService.IsTextBook(media.Format) && !Directory.Exists(media.FilePath))
        {
            var chapters = 0;
            try
            {
                chapters = bookService.CountChapters(
                    await bookService.GetEpubPathAsync(media.Id, media.FilePath));
            }
            catch (MobiNotSupportedException)
            {
                // Left at 0: /book reports the reason when the book is opened.
            }
            if (chapters > 0 && media.PageCount != chapters)
                await mediaRepository.UpdatePageCountAsync(media.Id, chapters);
            return Ok(new { pageCount = chapters, spreads = Array.Empty<bool>() });
        }

        var count = await archiveService.GetPageCountAsync(media.Id, media.FilePath);
        var spreads = await archiveService.GetSpreadsAsync(media.Id, media.FilePath);

        if (media.PageCount != count)
            await mediaRepository.UpdatePageCountAsync(media.Id, count);

        return Ok(new { pageCount = count, spreads });
    }

    [HttpGet("{id}/chapters")]
    public async Task<IActionResult> GetChapters(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null) return NotFound();
        if (media.MediaType != "folder")
            return BadRequest(new { error = "Media is not a folder." });

        var chapters = await mediaRepository.GetChaptersAsync(id);
        return Ok(chapters);
    }

    [HttpGet("{id}/cover")]
    public async Task<IActionResult> GetCover(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null)
            return NotFound();

        // ── Custom cover: rekindle-cover.{ext} takes priority ─────────────────
        // For folders the cover file sits in the directory itself;
        // for archives it sits alongside the archive file.
        var searchDir = media.MediaType == "folder"
            ? media.FilePath
            : Path.GetDirectoryName(media.FilePath);

        if (searchDir is not null)
        {
            var custom = FindCustomCover(searchDir);
            if (custom is not null)
                return PhysicalFile(custom, MimeTypeFor(custom));
        }

        // ── Generated cache ────────────────────────────────────────────────────
        if (media.CoverCachePath is not null)
        {
            var coverPath = Path.IsPathRooted(media.CoverCachePath)
                ? media.CoverCachePath
                : Path.GetFullPath(media.CoverCachePath, options.Value.CachePath);
            if (System.IO.File.Exists(coverPath))
                return PhysicalFile(coverPath, "image/jpeg");
        }

        // ── Fallback: stream first image from the archive ──────────────────────
        var stream = await archiveService.OpenCoverStreamAsync(media.FilePath);
        if (stream is null)
            return NotFound(new { error = "No cover image available." });

        return File(stream, "image/jpeg");
    }

    private static readonly string[] CustomCoverExtensions =
        [".png", ".jpg", ".jpeg", ".webp", ".gif"];

    private static string? FindCustomCover(string directory)
    {
        foreach (var ext in CustomCoverExtensions)
        {
            var path = Path.Combine(directory, $"rekindle-cover{ext}");
            if (System.IO.File.Exists(path))
                return path;
        }
        return null;
    }

    private static string MimeTypeFor(string filePath) =>
        Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png"  => "image/png",
            ".webp" => "image/webp",
            ".gif"  => "image/gif",
            _       => "image/jpeg",
        };

    [HttpGet("{id}/page/{pageNum:int}")]
    public async Task<IActionResult> GetPage(string id, int pageNum)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null)
            return NotFound();

        var pagePath = await archiveService.GetPagePathAsync(media.Id, media.FilePath, pageNum);
        if (pagePath is null)
            return NotFound(new { error = "Page not found." });

        // Update page count in DB on first extraction
        if (media.PageCount is null)
        {
            var count = await archiveService.GetPageCountAsync(media.Id, media.FilePath);
            await mediaRepository.UpdatePageCountAsync(media.Id, count);
        }

        var mimeType = GetImageMimeType(pagePath);
        return PhysicalFile(pagePath, mimeType);
    }

    /// A book's title and chapters, for reading it a chapter at a time. Open to every
    /// signed-in user, like comic pages.
    [HttpGet("{id}/book/manifest")]
    public async Task<IActionResult> GetBookManifest(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null || !BookService.IsTextBook(media.Format) || !System.IO.File.Exists(media.FilePath))
            return NotFound();

        try
        {
            var manifest = bookService.GetManifest(await bookService.GetEpubPathAsync(media.Id, media.FilePath));
            return manifest is null
                ? UnprocessableEntity(new { error = "This book couldn't be read." })
                : Ok(manifest);
        }
        catch (MobiNotSupportedException e)
        {
            return UnprocessableEntity(new { error = e.Message });
        }
    }

    /// One chapter, stylesheet or image from inside a book, streamed straight out of
    /// the archive. Open to every signed-in user: like comic pages, this is reading,
    /// and the book as a file stays behind the download permission.
    [HttpGet("{id}/book/content/{**path}")]
    public async Task<IActionResult> GetBookContent(string id, string path)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null || !BookService.IsTextBook(media.Format) || !System.IO.File.Exists(media.FilePath))
            return NotFound();

        try
        {
            var content = bookService.OpenContent(await bookService.GetEpubPathAsync(media.Id, media.FilePath), path);
            if (content is null) return NotFound();

            Response.Headers.CacheControl = "no-store";
            return File(content.Stream, content.ContentType);
        }
        catch (MobiNotSupportedException e)
        {
            return UnprocessableEntity(new { error = e.Message });
        }
    }

    /// The whole book as an EPUB, for saving a download. Needs the download permission
    /// because the client ends up holding a complete copy of the file. Kindle formats
    /// are converted on first request.
    [HttpGet("{id}/book")]
    [Authorize(Policy = PermissionPolicies.CanDownload)]
    public async Task<IActionResult> GetBook(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null || !BookService.IsTextBook(media.Format) || Directory.Exists(media.FilePath))
            return NotFound();

        if (!System.IO.File.Exists(media.FilePath))
            return NotFound(new { error = "File not found on server." });

        try
        {
            var path = await bookService.GetEpubPathAsync(media.Id, media.FilePath);
            return PhysicalFile(path, "application/epub+zip", enableRangeProcessing: true);
        }
        catch (MobiNotSupportedException e)
        {
            return UnprocessableEntity(new { error = e.Message });
        }
    }

    [HttpGet("{id}/download")]
    [Authorize(Policy = PermissionPolicies.CanDownload)]
    public async Task<IActionResult> Download(string id)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null)
            return NotFound();

        if (!System.IO.File.Exists(media.FilePath))
            return NotFound(new { error = "File not found on server." });

        var mimeType = GetArchiveMimeType(media.Format);
        var fileName = Path.GetFileName(media.FilePath);

        return PhysicalFile(media.FilePath, mimeType, fileName, enableRangeProcessing: true);
    }

    /// <summary>
    /// Marks a chapter as read for the signed-in user, or every chapter in a
    /// folder. It then counts as read however far into it they are, and stays so
    /// until unmarked; their reading progress isn't changed. Open to every level:
    /// it's the user's own reading state.
    /// </summary>
    [HttpPut("{id}/read-mark")]
    public Task<IActionResult> MarkRead(string id) => SetReadMark(id, marked: true);

    /// <summary>Removes a read mark from a chapter, or every chapter in a folder.</summary>
    [HttpDelete("{id}/read-mark")]
    public Task<IActionResult> UnmarkRead(string id) => ForChapters(id, async (userId, chapters) =>
    {
        await readMarkRepository.UnmarkAsync(userId, chapters);
        return new { markedRead = false, chapters = chapters.Count };
    });

    /// <summary>
    /// Leaves an archive, or every archive in a folder, out of the signed-in
    /// user's series progress: an annual or bundled volume they don't mean to
    /// read then doesn't keep the series from looking finished or up to date.
    /// The archive's own progress is kept. Open to every level.
    /// </summary>
    [HttpPut("{id}/tracking-ignore")]
    public Task<IActionResult> IgnoreTracking(string id) => ForChapters(id, async (userId, chapters) =>
    {
        await trackingIgnoreRepository.IgnoreAsync(userId, chapters, DateTime.UtcNow);
        return new { ignored = true, chapters = chapters.Count };
    });

    /// <summary>Counts an archive, or every archive in a folder, in series progress again.</summary>
    [HttpDelete("{id}/tracking-ignore")]
    public Task<IActionResult> TrackAgain(string id) => ForChapters(id, async (userId, chapters) =>
    {
        await trackingIgnoreRepository.TrackAsync(userId, chapters);
        return new { ignored = false, chapters = chapters.Count };
    });

    private Task<IActionResult> SetReadMark(string id, bool marked) => ForChapters(id, async (userId, chapters) =>
    {
        await readMarkRepository.MarkAsync(userId, chapters, DateTime.UtcNow);
        // Finished chapters may raise the series' progress on AniList.
        aniListSync.Enqueue(userId, id);
        return new { markedRead = marked, chapters = chapters.Count };
    });

    /// <summary>
    /// Runs <paramref name="change"/> for the signed-in user on the archive
    /// <paramref name="id"/>, or, for a folder, on every archive beneath it.
    /// </summary>
    private async Task<IActionResult> ForChapters(
        string id, Func<string, IReadOnlyCollection<string>, Task<object>> change)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null)
            return NotFound();
        var userId = GetUserId();
        if (userId is null)
            return Unauthorized();

        var chapters = media.MediaType == "folder"
            ? ArchivesUnder(id, await mediaRepository.GetNodesInLibrariesOfAsync([id]))
            : [id];
        return Ok(await change(userId, chapters));
    }

    private static List<string> ArchivesUnder(string folderId, IEnumerable<MediaNode> nodes)
    {
        var children = nodes.Where(n => n.ParentId is not null)
            .GroupBy(n => n.ParentId!)
            .ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<string>();
        var visited = new HashSet<string> { folderId };
        var stack = new Stack<string>([folderId]);
        while (stack.Count > 0)
        {
            if (!children.TryGetValue(stack.Pop(), out var list)) continue;
            foreach (var child in list)
            {
                if (!visited.Add(child.Id)) continue;
                if (child.IsFolder) stack.Push(child.Id);
                else result.Add(child.Id);
            }
        }
        return result;
    }

    [HttpPost("{id}/progress")]
    public async Task<IActionResult> UpdateProgress(string id, [FromBody] UpdateProgressRequest req)
    {
        var media = await mediaRepository.GetByIdAsync(id);
        if (media is null)
            return NotFound();

        var userId = GetUserId();
        if (userId is null)
            return Unauthorized();

        // Trust the client's write timestamp when supplied (clamped to now so a
        // skewed clock can't lock out later writes) — it preserves the true order
        // of offline-queued writes across devices. Arrival time otherwise.
        // Offset-less ISO strings bind as Kind=Unspecified, which ToUniversalTime
        // would reinterpret as SERVER-local time; treat them as the UTC the API
        // contract specifies instead.
        var now = DateTime.UtcNow;
        DateTime? clientUtc = req.LastReadAt is { } clientTs
            ? clientTs.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(clientTs, DateTimeKind.Utc)
                : clientTs.ToUniversalTime()
            : null;
        var lastReadAt = clientUtc is { } utc && utc < now ? utc : now;

        var progress = new ReadingProgress
        {
            UserId = userId,
            MediaId = id,
            CurrentPage = Math.Max(0, req.CurrentPage),
            IsCompleted = req.IsCompleted,
            PositionFraction = req.PositionFraction is { } f && double.IsFinite(f) ? Math.Clamp(f, 0, 1) : null,
            LastReadAt = lastReadAt
        };

        await progressRepository.UpsertAsync(progress, trustClientOrdering: req.LastReadAt is not null);

        // Return what is actually stored: the upsert may have rejected or clamped
        // this write, and echoing the request back would hide that from clients.
        var stored = await progressRepository.GetAsync(userId, id);

        // A finished chapter may raise the series' progress on AniList. Only
        // finishing counts, so ordinary page turns cost nothing.
        if (stored?.IsCompleted == true)
            aniListSync.Enqueue(userId, id);

        return Ok(stored ?? progress);
    }

    /// Reading state for the covers a client is showing: progress fraction,
    /// completion, and new-chapter counts. POST because a grid page or chapter
    /// list can carry hundreds of ids.
    [HttpPost("progress-summary")]
    public async Task<IActionResult> GetProgressSummary([FromBody] ProgressSummaryRequest req)
    {
        var userId = GetUserId();
        if (userId is null)
            return Unauthorized();

        var ids = (req.Ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count > ProgressSummaryService.MaxIds)
            return BadRequest(new { error = $"At most {ProgressSummaryService.MaxIds} ids per request." });

        return Ok(await progressSummaryService.GetAsync(userId, ids));
    }

    [HttpGet("{id}/progress")]
    public async Task<IActionResult> GetProgress(string id)
    {
        var userId = GetUserId();
        if (userId is null)
            return Unauthorized();

        var progress = await progressRepository.GetAsync(userId, id);
        return progress is null ? Ok(new { currentPage = 0, isCompleted = false }) : Ok(progress);
    }

    private string? GetUserId() =>
        User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub);

    private static string GetImageMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        _ => "image/jpeg"
    };

    private static string GetArchiveMimeType(string format) => format.ToLowerInvariant() switch
    {
        "epub" => "application/epub+zip",
        "pdf" => "application/pdf",
        "mobi" or "azw" or "azw3" => "application/x-mobipocket-ebook",
        _ => "application/octet-stream"
    };

    /// <param name="LastReadAt">
    /// Client-side time of the write (UTC). Optional for backwards compatibility;
    /// when present the server trusts it for ordering (see ProgressRepository).
    /// </param>
    public record UpdateProgressRequest(int CurrentPage, bool IsCompleted, DateTime? LastReadAt = null, double? PositionFraction = null);

    public record ProgressSummaryRequest(List<string>? Ids);
}
