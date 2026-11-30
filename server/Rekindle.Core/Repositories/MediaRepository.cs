using System.Data;
using Dapper;
using Rekindle.Core.Database;
using Rekindle.Core.Models;
using Rekindle.Core.Services;
using Rekindle.Core.Utilities;

namespace Rekindle.Core.Repositories;

public class MediaRepository(DbConnectionFactory factory)
{
    private const string SelectColumns = """
        id, library_id AS LibraryId, title, series, volume, file_path AS FilePath,
        format, page_count AS PageCount, cover_cache_path AS CoverCachePath,
        media_type AS MediaType, relative_path AS RelativePath,
        parent_id AS ParentId, added_at AS AddedAt
        """;

    /// Returns top-level media only (no chapter children), natural-sorted.
    public async Task<(IEnumerable<Media> Items, int Total)> GetPagedAsync(string libraryId, int page, int pageSize)
    {
        using var conn = factory.Create();

        // Fetch all top-level items so natural sort can work across the full
        // dataset before slicing into pages.
        var all = await conn.QueryAsync<Media>(
            $"""
            SELECT {SelectColumns}
            FROM media
            WHERE library_id = @libraryId AND parent_id IS NULL;
            """,
            new { libraryId });

        var nc = NaturalStringComparer.Instance;
        var sorted = all
            .OrderBy(m => m.Series, nc)
            .ThenBy(m => m.Volume)
            .ThenBy(m => m.Title, nc)
            .ToList();

        var offset = (page - 1) * pageSize;
        return (sorted.Skip(offset).Take(pageSize), sorted.Count);
    }

    public async Task<Media?> GetByIdAsync(string id)
    {
        using var conn = factory.Create();
        return await conn.QuerySingleOrDefaultAsync<Media>(
            $"SELECT {SelectColumns} FROM media WHERE id = @id;",
            new { id });
    }

    /// Returns all folders in a library whose title contains [query] (case-insensitive),
    /// at any nesting depth. Archives are excluded — mediaType must be "folder".
    public async Task<IEnumerable<Media>> SearchFoldersAsync(string libraryId, string query)
    {
        using var conn = factory.Create();
        // Escape LIKE metacharacters so a query containing % or _ matches those
        // literals instead of acting as wildcards.
        var escaped = query
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        var pattern = $"%{escaped}%";
        var rows = await conn.QueryAsync<Media>(
            $"""
            SELECT {SelectColumns}
            FROM media
            WHERE library_id = @libraryId
              AND media_type = 'folder'
              AND (title LIKE @pattern ESCAPE '\' OR series LIKE @pattern ESCAPE '\')
            ORDER BY relative_path;
            """,
            new { libraryId, pattern });
        return rows;
    }

    /// Returns all chapter entries for a folder, natural-sorted by file path.
    /// Every media row in the libraries that contain any of <paramref name="mediaIds"/>,
    /// reduced to the fields a progress summary needs.
    public async Task<IReadOnlyList<MediaNode>> GetNodesInLibrariesOfAsync(IEnumerable<string> mediaIds)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync<MediaNodeRow>(
            """
            SELECT id, parent_id AS ParentId, media_type AS MediaType,
                   page_count AS PageCount, added_at AS AddedAt
            FROM media
            WHERE library_id IN (SELECT DISTINCT library_id FROM media WHERE id IN @mediaIds);
            """,
            new { mediaIds });

        return rows
            .Select(r => new MediaNode(r.Id, r.ParentId, r.MediaType, r.PageCount, r.AddedAt))
            .ToList();
    }

    // Dapper maps SQLite INTEGER columns as Int64 and refuses to bind them to a
    // record constructor's int parameter, so rows land here first.
    private sealed class MediaNodeRow
    {
        public string Id { get; set; } = string.Empty;
        public string? ParentId { get; set; }
        public string MediaType { get; set; } = "archive";
        public int? PageCount { get; set; }
        public DateTime AddedAt { get; set; }
    }

    /// Every archive at any depth beneath the folder.
    public async Task<IReadOnlyList<Media>> GetArchivesUnderAsync(string folderId)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync<Media>(
            $"""
            WITH RECURSIVE under(id) AS (
                SELECT id FROM media WHERE parent_id = @folderId
                UNION
                SELECT m.id FROM media m JOIN under u ON m.parent_id = u.id
            )
            SELECT {SelectColumns}
            FROM media
            WHERE id IN (SELECT id FROM under) AND media_type = 'archive';
            """,
            new { folderId });
        return rows.ToList();
    }

    /// Every folder in the given libraries, at any depth.
    public async Task<IReadOnlyList<Media>> GetFoldersInLibrariesAsync(IReadOnlyCollection<string> libraryIds)
    {
        if (libraryIds.Count == 0) return [];
        using var conn = factory.Create();
        var rows = await conn.QueryAsync<Media>(
            $"""
            SELECT {SelectColumns}
            FROM media
            WHERE library_id IN @libraryIds AND media_type = 'folder';
            """,
            new { libraryIds });
        return rows.ToList();
    }

    public async Task<IEnumerable<Media>> GetChaptersAsync(string parentId)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync<Media>(
            $"""
            SELECT {SelectColumns}
            FROM media
            WHERE parent_id = @parentId;
            """,
            new { parentId });

        return rows.OrderBy(m => m.FilePath, NaturalStringComparer.Instance);
    }

    public async Task<IEnumerable<MediaPathEntry>> GetAllPathsForLibraryAsync(string libraryId)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync(
            "SELECT id, file_path, media_type, parent_id FROM media WHERE library_id = @libraryId;",
            new { libraryId });
        return rows.Select(r => new MediaPathEntry(
            (string)r.id,
            (string)r.file_path,
            (string)r.media_type,
            (string?)r.parent_id));
    }

    /// The file name and title of every text book in a library, to tell what it
    /// already holds.
    public async Task<IReadOnlyList<BookName>> GetBookNamesForLibraryAsync(string libraryId)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync(
            """
            SELECT file_path, title FROM media
            WHERE library_id = @libraryId AND media_type = 'archive'
              AND lower(format) IN ('epub', 'mobi', 'azw', 'azw3');
            """,
            new { libraryId });
        return rows.Select(r => new BookName(Path.GetFileName((string)r.file_path), (string)r.title)).ToList();
    }

    public async Task InsertAsync(Media media)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            INSERT INTO media
                (id, library_id, title, series, volume, file_path, format,
                 page_count, cover_cache_path, media_type, relative_path, parent_id, added_at)
            VALUES
                (@Id, @LibraryId, @Title, @Series, @Volume, @FilePath, @Format,
                 @PageCount, @CoverCachePath, @MediaType, @RelativePath, @ParentId, @AddedAt);
            """, media);
    }

    public async Task UpdateParentAsync(string id, string? parentId)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            "UPDATE media SET parent_id = @parentId WHERE id = @id;",
            new { id, parentId });
    }

    public async Task UpdateCoverAsync(string id, string coverCachePath)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            "UPDATE media SET cover_cache_path = @coverCachePath WHERE id = @id;",
            new { id, coverCachePath });
    }

    public async Task UpdatePageCountAsync(string id, int pageCount)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            "UPDATE media SET page_count = @pageCount WHERE id = @id;",
            new { id, pageCount });
    }

    /// Deletes by file path, recursively removing all descendants first.
    public async Task DeleteByFilePathAsync(string filePath)
    {
        using var conn = factory.Create();
        var id = await conn.ExecuteScalarAsync<string?>(
            "SELECT id FROM media WHERE file_path = @filePath;", new { filePath });
        if (id is not null)
            await DeleteDescendantsAsync(conn, id);
        await conn.ExecuteAsync("DELETE FROM media WHERE file_path = @filePath;", new { filePath });
    }

    private static async Task DeleteDescendantsAsync(IDbConnection conn, string parentId)
    {
        var children = (await conn.QueryAsync(
            "SELECT id, media_type FROM media WHERE parent_id = @parentId;",
            new { parentId })).ToList();

        foreach (var child in children)
        {
            if ((string)child.media_type == "folder")
                await DeleteDescendantsAsync(conn, (string)child.id);
        }

        await conn.ExecuteAsync(
            "DELETE FROM media WHERE parent_id = @parentId;", new { parentId });
    }

    public async Task<int> CountAsync()
    {
        using var conn = factory.Create();
        return await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM media;");
    }
}

public record MediaPathEntry(string Id, string FilePath, string MediaType, string? ParentId);
public record BookName(string FileName, string Title);
